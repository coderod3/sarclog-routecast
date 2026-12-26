using System.Text;
using System.Text.Json;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Pavement;

public sealed record ValhallaOptions(double ChunkMeters = 170_000, int Concurrency = 1, TimeSpan Interval = default, int MaxCalls = 60);

// Segunda fonte de pavimento, consultada quando a HERE Map Attributes não responde.
public sealed class ValhallaSurface(HttpClient http, TimeProvider clock, ValhallaOptions options) : IPavementProvider
{
    private const double MaxGapMeters = 1000, MaxOffsetMeters = 50;
    private const string SourceName = "OpenStreetMap (Valhalla)";
    public string Name => "Valhalla";
    private readonly SemaphoreSlim slots = new(Math.Max(1, options.Concurrency));
    private readonly Lock pace = new();
    private DateTimeOffset next;

    private sealed record Span(string Reference, int First, int Last);
    private sealed record Trace(List<Position> Points, List<Span> Spans)
    {
        public HashSet<int> Skipped { get; init; } = [];
    }
    private readonly record struct Edge(double Meters, bool? Paved);
    private readonly record struct Match(int Edge, double Along, bool Matched, bool Valid, bool Break);
    private sealed record Matching(Edge[] Edges, Match[] Points);

    public async Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct)
    {
        var intervals = new Dictionary<string, PavementPiece[]>();
        int calls = 0;
        PavementResult? failure = null;
        var traces = Traces(sections, wanted).Take(options.MaxCalls).ToArray();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAll(traces.Select(async trace =>
        {
            try
            {
                await slots.WaitAsync(stop.Token);
                try
                {
                    await PaceAsync(stop.Token);
                    Interlocked.Increment(ref calls);
                    var (matches, error) = await RequestAsync(trace, stop.Token);
                    Keep(trace, matches);
                    if (error == null && WithoutUnmatched(trace, matches) is { } retry)
                    {
                        await PaceAsync(stop.Token);
                        Interlocked.Increment(ref calls);
                        (matches, error) = await RequestAsync(retry, stop.Token);
                        Keep(retry, matches);
                    }
                    if (error == null) return;
                    lock (intervals) failure ??= error;
                    await stop.CancelAsync();
                }
                finally { slots.Release(); }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }));

        void Keep(Trace trace, Matching? matching)
        {
            if (matching == null) return;
            lock (intervals)
                foreach (var (reference, pieces) in Read(trace, matching))
                    if (!intervals.TryGetValue(reference, out var known) || Unknown(pieces) < Unknown(known))
                        intervals[reference] = pieces;
        }

        lock (intervals)
        {
            var status = failure?.Status ?? (ct.IsCancellationRequested ? "Timeout" :
                wanted.All(r => intervals.TryGetValue(r, out var p) && PavementSource.Known(p)) ? "Matched" : "Partial");
            return new([], status, calls) { Intervals = intervals, RetryAfter = failure?.RetryAfter, FailureUtc = failure?.FailureUtc };
        }
    }

    private async Task PaceAsync(CancellationToken ct)
    {
        if (options.Interval <= TimeSpan.Zero) return;
        TimeSpan wait;
        lock (pace)
        {
            var now = clock.GetUtcNow();
            var start = next > now ? next : now;
            next = start + options.Interval;
            wait = start - now;
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, clock, ct);
    }

    private IEnumerable<Trace> Traces(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted)
    {
        var claimed = new HashSet<string>();
        foreach (var section in sections)
        {
            Trace? trace = null;
            double meters = 0;
            for (int i = 0; i < section.Spans.Length; i++)
            {
                var span = section.Spans[i];
                int last = i + 1 < section.Spans.Length ? section.Spans[i + 1].Offset : section.Geometry.Length - 1;
                bool include = span.SegmentRef is { } reference && wanted.Contains(reference) && claimed.Add(reference);
                if (trace != null && (!include || meters >= options.ChunkMeters))
                {
                    yield return trace;
                    trace = null;
                }
                if (!include) continue;
                if (trace == null)
                {
                    trace = new([section.Geometry[span.Offset]], []);
                    meters = 0;
                }
                int first = trace.Points.Count - 1;
                for (int v = span.Offset + 1; v <= last; v++)
                {
                    var from = section.Geometry[v - 1];
                    var to = section.Geometry[v];
                    var length = RouteSegmenter.Distance(from, to);
                    int parts = Math.Max(1, (int)Math.Ceiling(length / MaxGapMeters));
                    for (int p = 1; p < parts; p++) trace.Points.Add(RouteSegmenter.Interpolate(from, to, length * p / parts));
                    trace.Points.Add(to);
                    meters += length;
                }
                trace.Spans.Add(new(span.SegmentRef!, first, trace.Points.Count - 1));
            }
            if (trace != null) yield return trace;
        }
    }

    // Um ponto da HERE fora do mapa interrompe a leitura. A consulta é repetida sem ele.
    private static Trace? WithoutUnmatched(Trace trace, Matching? matching)
    {
        if (matching == null) return null;
        var skipped = Enumerable.Range(1, Math.Max(0, trace.Points.Count - 2)).Where(i => !matching.Points[i].Matched).ToHashSet();
        return skipped.Count > 0 && skipped.Count < trace.Points.Count / 2 ? trace with { Skipped = skipped } : null;
    }

    private static double Unknown(PavementPiece[] pieces) => pieces.Where(p => p.Paved == null).Sum(p => p.End - p.Start);

    private async Task<(Matching?, PavementResult? Failure)> RequestAsync(Trace trace, CancellationToken ct)
    {
        static PavementResult Failed(string status) => new([], status, 0);
        try
        {
            using var content = JsonContent.Create(new
            {
                encoded_polyline = Encode(trace.Points.Where((_, i) => !trace.Skipped.Contains(i))),
                costing = "auto",
                shape_match = "map_snap",
                filters = new
                {
                    action = "include",
                    attributes = new[] { "edge.length", "edge.surface", "edge.unpaved", "matched.point", "matched.type",
                        "matched.edge_index", "matched.begin_route_discontinuity", "matched.end_route_discontinuity",
                        "matched.distance_along_edge", "matched.distance_from_trace_point" }
                }
            });
            using var response = await http.PostAsync("trace_attributes", content, ct);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 400) return (null, null);
                var retry = response.Headers.RetryAfter;
                return (null, Failed($"HTTP {(int)response.StatusCode}") with
                { RetryAfter = retry?.Delta ?? retry?.Date - clock.GetUtcNow(), FailureUtc = clock.GetUtcNow() });
            }
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return (Parse(trace, doc.RootElement), null);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (null, Failed("Unavailable"));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            return (null, Failed("InvalidPayload"));
        }
    }

    private static Matching Parse(Trace trace, JsonElement root)
    {
        var edges = root.GetProperty("edges").EnumerateArray().Select(e => new Edge(
            e.TryGetProperty("length", out var km) ? km.GetDouble() * 1000 : 0, Paved(e))).ToArray();
        var matches = root.GetProperty("matched_points").EnumerateArray().Select(m =>
        {
            bool Flag(string name) => m.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            double Number(string name) => m.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
            int edge = m.TryGetProperty("edge_index", out var index) && index.TryGetInt32(out var n) && n >= 0 && n < edges.Length ? n : -1;
            bool matched = m.TryGetProperty("type", out var type) && type.GetString() is "matched" or "interpolated";
            return new Match(edge, Math.Clamp(Number("distance_along_edge"), 0, 1),
                matched && edge >= 0, matched && edge >= 0 && Number("distance_from_trace_point") <= MaxOffsetMeters,
                Flag("begin_route_discontinuity"));
        }).ToArray();
        if (matches.Length != trace.Points.Count - trace.Skipped.Count) throw new FormatException();
        var next = 0;
        return new(edges, [.. trace.Points.Select((_, i) => trace.Skipped.Contains(i) ? default : matches[next++])]);
    }

    private static Dictionary<string, PavementPiece[]> Read(Trace trace, Matching matching)
    {
        var at = new double[trace.Points.Count];
        for (int i = 1; i < at.Length; i++) at[i] = at[i - 1] + RouteSegmenter.Distance(trace.Points[i - 1], trace.Points[i]);
        var parts = new List<(double Start, double End, bool? Paved)>();
        for (int i = 0, j; i < at.Length - 1; i = j)
        {
            for (j = i + 1; trace.Skipped.Contains(j); j++) { }
            double cursor = at[i];
            foreach (var (meters, paved) in Between(matching.Points[i], matching.Points[j], matching.Edges, at[j] - at[i], j > i + 1))
            {
                parts.Add((cursor, cursor + meters, paved));
                cursor += meters;
            }
        }
        var result = new Dictionary<string, PavementPiece[]>();
        int from = 0;
        foreach (var span in trace.Spans)
        {
            double start = at[span.First], end = at[span.Last], total = end - start;
            if (total <= 0) continue;
            while (from < parts.Count && parts[from].End <= start) from++;
            var pieces = new List<PavementPiece>();
            for (int i = from; i < parts.Count && parts[i].Start < end; i++)
            {
                var paved = parts[i].Paved;
                double first = pieces.Count == 0 ? 0 : pieces[^1].End;
                while (i + 1 < parts.Count && parts[i + 1].Start < end && parts[i + 1].Paved == paved) i++;
                bool last = i + 1 >= parts.Count || parts[i + 1].Start >= end;
                double stop = last ? 1 : Math.Clamp((parts[i].End - start) / total, first, 1);
                if (stop > first) pieces.Add(new(first, stop, paved, false, paved == null ? "Gap" : SourceName));
            }
            result[span.Reference] = [.. pieces];
        }
        return result;
    }

    private static IEnumerable<(double Meters, bool? Paved)> Between(Match a, Match b, Edge[] edges, double length, bool bridged)
    {
        if (!a.Valid || !b.Valid || a.Break || b.Edge < a.Edge) return [(length, null)];
        if (bridged)
        {
            double route = a.Edge == b.Edge ? edges[a.Edge].Meters * (b.Along - a.Along) : edges[a.Edge].Meters * (1 - a.Along)
                + Enumerable.Range(a.Edge + 1, b.Edge - a.Edge - 1).Sum(e => edges[e].Meters) + edges[b.Edge].Meters * b.Along;
            if (Math.Abs(route - length) > Math.Max(MaxOffsetMeters, length * 0.1)) return [(length, null)];
        }
        if (a.Edge == b.Edge) return [(length, edges[a.Edge].Paved)];
        var weights = new List<(double Meters, bool? Paved)> { (edges[a.Edge].Meters * (1 - a.Along), edges[a.Edge].Paved) };
        for (int e = a.Edge + 1; e < b.Edge; e++) weights.Add((edges[e].Meters, edges[e].Paved));
        weights.Add((edges[b.Edge].Meters * b.Along, edges[b.Edge].Paved));
        var total = weights.Sum(w => w.Meters);
        if (total > 0) return weights.Where(w => w.Meters > 0).Select(w => (length * w.Meters / total, w.Paved));
        return [(length, weights[0].Paved == weights[^1].Paved ? weights[0].Paved : null)];
    }

    private static bool? Paved(JsonElement edge)
    {
        if (edge.TryGetProperty("unpaved", out var unpaved) && unpaved.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return unpaved.ValueKind == JsonValueKind.False;
        return edge.TryGetProperty("surface", out var surface) && surface.ValueKind == JsonValueKind.String ? surface.GetString() switch
        {
            "paved_smooth" or "paved" or "paved_rough" => true,
            "compacted" or "dirt" or "gravel" or "path" or "impassable" => false,
            _ => null
        } : null;
    }

    private static string Encode(IEnumerable<Position> points)
    {
        var text = new StringBuilder();
        long lat = 0, lon = 0;
        foreach (var point in points)
        {
            Write((long)Math.Round(point.Latitude * 1e6), ref lat);
            Write((long)Math.Round(point.Longitude * 1e6), ref lon);
        }
        return text.ToString();

        void Write(long value, ref long previous)
        {
            var delta = value - previous;
            previous = value;
            var bits = delta < 0 ? ~(delta << 1) : delta << 1;
            for (; bits >= 0x20; bits >>= 5) text.Append((char)((0x20 | (int)(bits & 0x1f)) + 63));
            text.Append((char)((int)bits + 63));
        }
    }
}
