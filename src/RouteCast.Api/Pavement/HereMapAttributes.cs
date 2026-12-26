using System.Text.Json;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Pavement;

public sealed class HereMapAttributes(HttpClient http, string key, int maxBatches = 5) : IPavementProvider
{
    public string Name => "HERE";

    public Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct) =>
        GetAsync(wanted, ct);

    private sealed record Row(SegmentReference Reference, bool? Paved);

    public async Task<PavementResult> GetAsync(IEnumerable<string> references, CancellationToken ct)
    {
        var parsed = references.Distinct().ToDictionary(raw => raw, SegmentReference.Parse);
        var ambiguous = parsed.Values.OfType<SegmentReference>().Where(r => r.Prefix != "")
            .GroupBy(r => (r.Id, r.Direction)).Where(g => g.Select(r => r.Prefix).Distinct().Count() > 1)
            .Select(g => g.Key).ToHashSet();
        var groups = parsed.Where(pair => pair.Value != null).GroupBy(pair => pair.Value!.Projection).ToArray();
        var intervals = new Dictionary<string, PavementPiece[]>();
        var values = new Dictionary<string, bool>();
        int calls = 0, requested = 0;
        PavementResult Result(string status) => new(values, status, calls)
        {
            Intervals = intervals,
            Unrequested = parsed.Count - requested
        };
        if (groups.Length == 0) return Result("NoDirectedRefs");
        foreach (var batch in groups.Chunk(64))
        {
            ct.ThrowIfCancellationRequested();
            if (calls >= maxBatches) return Result("Budget");
            var refs = string.Join(';', batch.Select(g => g.Key));
            var uri = "https://smap.hereapi.com/v8/maps/attributes/segments?attributes=LINK_ATTRIBUTE_FCn(PAVED)" +
                "&segmentRefs=" + Uri.EscapeDataString(refs) + "&apiKey=" + Uri.EscapeDataString(key);
            try
            {
                calls++;
                requested += batch.Sum(g => g.Count());
                using var response = await http.GetAsync(uri, ct);
                if (!response.IsSuccessStatusCode)
                {
                    var retry = response.Headers.RetryAfter;
                    return Result($"HTTP {(int)response.StatusCode}") with
                    {
                        FailureUtc = response.Headers.Date ?? DateTimeOffset.UtcNow,
                        CorrelationSuffix = RequestSuffix(response),
                        RetryAfter = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow,
                        ErrorCode = await SafeCode(response, ct)
                    };
                }
                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var rows = ReadRows(doc.RootElement).ToArray();
                foreach (var group in batch)
                    foreach (var (raw, reference) in group)
                    {
                        var r = reference!;
                        var parts = Partition(r, ambiguous.Contains((r.Id, r.Direction))
                            ? rows.Where(row => row.Reference.Prefix != "" && row.Reference.Prefix == r.Prefix).ToArray()
                            : rows);
                        intervals[raw] = parts;
                        if (parts[0].Paved is bool paved && parts.All(p => p.Paved == paved)) values[raw] = paved;
                    }
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException or KeyNotFoundException
                or InvalidOperationException or ArgumentException || e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return Result("Unavailable");
            }
        }
        return Result(intervals.Count == parsed.Count && intervals.Values.All(parts => parts.All(p => p.Paved != null))
            ? "Matched" : "Partial");
    }

    private static string? RequestSuffix(HttpResponseMessage response)
    {
        foreach (var name in new[] { "X-Correlation-ID", "X-Request-ID", "HERE-Request-ID" })
            if (response.Headers.TryGetValues(name, out var values) &&
                Guid.TryParse(values.FirstOrDefault(), out var id)) return id.ToString("N")[^8..];
        return null;
    }

    private static async Task<string?> SafeCode(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("code", out var code))
                return null;
            string value = code.ToString();
            return System.Text.RegularExpressions.Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{1,32}\z") ? value : null;
        }
        catch (JsonException) { return null; }
    }

    private static IEnumerable<Row> ReadRows(JsonElement root)
    {
        foreach (var segment in root.GetProperty("segments").EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Object || !segment.TryGetProperty("segmentRef", out var field)
                || field.ValueKind != JsonValueKind.String) continue;
            var interval = SegmentReference.Parse(SegmentReference.Expand(field.GetString(), root));
            if (interval == null || !segment.TryGetProperty("attributes", out var attrs) ||
                attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty("LINK_ATTRIBUTE_FCN", out var list)
                || list.ValueKind != JsonValueKind.Array) continue;
            if (segment.TryGetProperty("attributeDirection", out var direction) &&
                direction.GetString() != interval.Direction) continue;
            foreach (var row in list.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                if (row.TryGetProperty("attributeDirection", out var sign) && sign.GetString() != interval.Direction)
                    continue;
                var piece = interval;
                if (row.TryGetProperty("segmentRef", out var part))
                {
                    var parsed = SegmentReference.Parse(SegmentReference.Expand(part.GetString(), root));
                    if (parsed == null || !interval.Matches(parsed) || parsed.Start < interval.Start || parsed.End > interval.End)
                        continue;
                    piece = parsed.Prefix == "" ? parsed with { Prefix = interval.Prefix } : parsed;
                }
                else if (list.GetArrayLength() != 1) continue;
                yield return new(piece, row.TryGetProperty("PAVED", out var paved) && paved.ValueKind == JsonValueKind.String
                    ? paved.GetString() switch { "Y" => true, "N" => false, _ => null } : null);
            }
        }
    }

    private static PavementPiece[] Partition(SegmentReference r, Row[] rows)
    {
        var pieces = rows.Where(p => r.Matches(p.Reference) && p.Reference.Start < r.End &&
            p.Reference.End > r.Start).ToArray();
        var bounds = pieces.SelectMany(p => new[] { Math.Max(p.Reference.Start, r.Start), Math.Min(p.Reference.End, r.End) })
            .Append(r.Start).Append(r.End).Distinct().Order().ToArray();
        var result = new List<PavementPiece>();
        double Fraction(decimal x) => (double)((x - r.Start) / (r.End - r.Start));
        for (int i = 1; i < bounds.Length; i++)
        {
            var cover = pieces.Where(p => p.Reference.Start <= bounds[i - 1] && p.Reference.End >= bounds[i]).ToArray();
            var states = cover.Select(p => p.Paved).Distinct().ToArray();
            bool conflict = states.Contains(true) && states.Contains(false);
            result.Add(new(Fraction(bounds[i - 1]), Fraction(bounds[i]), states.Length == 1 ? states[0] : null,
                conflict, cover.Length == 0 ? "Gap" : "LINK_ATTRIBUTE_FCN"));
        }
        return [.. result];
    }
}
