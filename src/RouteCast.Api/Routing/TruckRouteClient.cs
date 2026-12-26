using System.Collections.Immutable;
using System.Text.Json;
using static RouteCast.Api.Routing.FlexiblePolylineDecoder;

namespace RouteCast.Api.Routing;

public sealed record TruckProfile(int HeightCm, int WidthCm, int LengthCm,
    int GrossWeightKg, int CurrentWeightKg);

public sealed record TruckRequest(Vertex Origin, Vertex Destination, TruckProfile Vehicle, int Alternatives = 2,
    DateTimeOffset? DepartureTime = null, Vertex[]? Via = null);

public sealed record TruckSpan(int Offset, double? LengthMeters, TimeSpan? Duration,
    string? SegmentRef, ImmutableArray<string>? Attributes, JsonElement Details);

public sealed record TruckSection(string? Id, ImmutableArray<Vertex> Geometry, double LengthMeters,
    TimeSpan Duration, ImmutableArray<TruckSpan> Spans, ImmutableArray<JsonElement> Notices)
{
    public Vertex? OriginalArrival { get; init; }
    public Vertex? OriginalDeparture { get; init; }
}

public sealed record TruckRoute(string? Id, ImmutableArray<TruckSection> Sections, ImmutableArray<JsonElement> Notices)
{
    public bool RequiresReview => Notices.Concat(Sections.SelectMany(s => s.Notices))
        .Any(n => !n.TryGetProperty("severity", out var severity) ||
            severity.GetString() is not ("info" or "warning"));

    public double LengthMeters => Sections.Sum(s => s.LengthMeters);
    public TimeSpan Duration => TimeSpan.FromTicks(Sections.Sum(s => s.Duration.Ticks));
}

public sealed record TruckRoutes(TruckRequest Request, TruckRoute Primary,
    ImmutableArray<TruckRoute> Alternatives, ImmutableArray<JsonElement> Notices)
{
    public IEnumerable<TruckRoute> UnblockedRoutes => Notices.IsEmpty
        ? Alternatives.Prepend(Primary).Where(route => !route.RequiresReview)
        : [];
}

public sealed class TruckRouteClient(HttpClient http, string apiKey)
{
    public async Task<TruckRoutes> CalculateAsync(TruckRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Vehicle);
        var v = request.Vehicle;
        if (request.Alternatives is < 0 or > 2 || v.HeightCm <= 0 || v.WidthCm <= 0 ||
            v.LengthCm <= 0 || v.CurrentWeightKg <= 0 || v.GrossWeightKg < v.CurrentWeightKg)
            throw new ArgumentOutOfRangeException(nameof(request));
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("HERE key required.");
        cancellationToken.ThrowIfCancellationRequested();
        var url = "v8/routes?transportMode=truck&return=summary,polyline,elevation,travelSummary" +
            "&spans=length,duration,streetAttributes,segmentRef,notices" +
            $"&origin={Coordinates(request.Origin)}&destination={Coordinates(request.Destination)}" +
            $"&alternatives={request.Alternatives}&vehicle[height]={v.HeightCm}&vehicle[width]={v.WidthCm}" +
            $"&vehicle[length]={v.LengthCm}&vehicle[grossWeight]={v.GrossWeightKg}" +
            $"&vehicle[currentWeight]={v.CurrentWeightKg}&apiKey={Uri.EscapeDataString(apiKey)}";

        foreach (var stop in request.Via ?? []) url += "&via=" + Coordinates(stop);
        if (request.DepartureTime is { } departure)
            url += "&departureTime=" + Uri.EscapeDataString(departure.UtcDateTime.ToString("O",
                System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            using var response = await http.GetAsync(url, cancellationToken);
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = json.RootElement;
            var routes = root.GetProperty("routes").EnumerateArray().Select(route =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sections = route.GetProperty("sections").EnumerateArray().Select(ParseSection).ToImmutableArray();
                if (sections.IsEmpty) throw new InvalidDataException("HERE returned an empty route.");
                return new TruckRoute(Text(route, "id"), sections, Notices(route));
            }).ToImmutableArray();
            if (routes.Length == 0 || routes.Length > request.Alternatives + 1)
                throw new InvalidDataException("Unexpected HERE route count.");
            return new(request, routes[0], routes[1..], Notices(root));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("HERE routing canceled.", cancellationToken);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            throw new TimeoutException("HERE routing timed out.");
        }
        catch (HttpRequestException error)
        {
            throw new HttpRequestException("HERE routing request failed.", null, error.StatusCode);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or ArgumentException or OverflowException or IOException or InvalidDataException)
        {
            throw new InvalidDataException("Invalid HERE routing response.");
        }
    }

    private static string Coordinates(Vertex p)
    {
        Validate(p);
        return FormattableString.Invariant($"{p.Latitude},{p.Longitude}");
    }

    private static void Validate(Vertex p)
    {
        if (!(p.Latitude is >= -90 and <= 90 && p.Longitude is >= -180 and <= 180))
            throw new ArgumentOutOfRangeException(nameof(p));
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static string? SegmentReference(JsonElement span)
    {
        if (!span.TryGetProperty("segmentRef", out var reference) || reference.ValueKind == JsonValueKind.Null)
            return null;
        return reference.ValueKind == JsonValueKind.String ? reference.GetString() : reference.GetRawText();
    }

    private static ImmutableArray<JsonElement> Notices(JsonElement obj) =>
        obj.TryGetProperty("notices", out var items)
            ? items.EnumerateArray().Select(n =>
            {
                if (n.ValueKind != JsonValueKind.Object) throw new JsonException();
                _ = Text(n, "severity");
                return n.Clone();
            }).ToImmutableArray() : [];

    private static TruckSection ParseSection(JsonElement section)
    {
        var vertices = DecodeGeometry(section.GetProperty("polyline").GetString()!).ToImmutableArray();
        foreach (var point in vertices) Validate(point);
        var summary = section.TryGetProperty("travelSummary", out var travel) ? travel : section.GetProperty("summary");
        var length = summary.GetProperty("length").GetDouble();
        var duration = TimeSpan.FromSeconds(summary.GetProperty("duration").GetDouble());
        if (vertices.Length < 2 || !double.IsFinite(length) || length < 0 || duration <= TimeSpan.Zero)
            throw new InvalidDataException("Invalid HERE section.");

        var notices = Notices(section);
        var spans = ImmutableArray.CreateBuilder<TruckSpan>();
        if (section.TryGetProperty("spans", out var items))
        {
            foreach (var span in items.EnumerateArray())
            {
                int offset = span.GetProperty("offset").GetInt32();
                if (offset < 0 || offset >= vertices.Length - 1 || spans.Count > 0 && offset <= spans[^1].Offset)
                    throw new InvalidDataException("Invalid HERE span offset.");
                double? distance = span.TryGetProperty("length", out var meters) ? meters.GetDouble() : null;
                TimeSpan? time = span.TryGetProperty("duration", out var seconds)
                    ? TimeSpan.FromSeconds(seconds.GetDouble()) : null;
                if (distance is double d && (!double.IsFinite(d) || d < 0) || time < TimeSpan.Zero)
                    throw new InvalidDataException("Invalid HERE span metrics.");
                if (span.TryGetProperty("notices", out var references))
                    foreach (var reference in references.EnumerateArray())
                        if ((uint)reference.GetInt32() >= notices.Length) throw new JsonException();
                spans.Add(new(offset, distance, time,
                    RouteCast.Api.Pavement.SegmentReference.Expand(SegmentReference(span), section),
                    span.TryGetProperty("streetAttributes", out var attrs) ? attrs.Deserialize<ImmutableArray<string>>() : null,
                    span.Clone()));
            }
        }
        Vertex? Original(string end)
        {
            if (!section.TryGetProperty(end, out var waypoint) || !waypoint.TryGetProperty("place", out var place) ||
                !place.TryGetProperty("originalLocation", out var loc)) return null;
            var v = new Vertex(loc.GetProperty("lat").GetDouble(), loc.GetProperty("lng").GetDouble(), null);
            Validate(v);
            return v;
        }
        return new(Text(section, "id"), vertices, length, duration, spans.ToImmutable(), notices)
        { OriginalArrival = Original("arrival"), OriginalDeparture = Original("departure") };
    }
}
