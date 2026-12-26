using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RouteCast.Api.Routing;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using static RouteCast.Api.Routing.FlexiblePolylineDecoder;

namespace RouteCast.Api.Analysis;

public sealed record AnalysisInput(Position Origin, Position Destination, TruckProfile Truck,
    VehicleRiskProfile Vehicle, CargoRiskProfile Cargo, DateTimeOffset Planned, bool WithStops = false,
    bool Meal = false, int DailyHours = 10, int WindowHours = 6, Position[]? Via = null);

public sealed record Itinerary(RouteSection[] Sections, bool Blocked, string[] Notices)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public RouteRestriction[]? Restrictions { get; init; }
}

public sealed record RouteRestriction(Position At, double StartMeters, double Meters, string[] Limits, bool TimeDependent);

public interface IRouteSource
{
    Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct);
}

public sealed class HereRoutes(TruckRouteClient client, TimeProvider clock, int alternatives = 2) : IRouteSource
{
    private const double RoadFactor = 1.3, AverageKph = 60;
    private const double StopToleranceMeters = 1000;

    public async Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
    {
        static Vertex At(Position p) => new(p.Latitude, p.Longitude, null);
        var routes = await client.CalculateAsync(new(At(input.Origin), At(input.Destination), input.Truck, alternatives,
            Departure(input, clock.GetUtcNow()), input.Via?.Select(At).ToArray()), ct);
        return routes.Alternatives.Prepend(routes.Primary).Select(route =>
        {
            bool missingStop = !VisitsStops(route, input.Via ?? []);
            var notices = routes.Notices.Concat(route.Notices).Concat(route.Sections.SelectMany(s => s.Notices))
                .Select(n => n.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                    && System.Text.RegularExpressions.Regex.IsMatch(code.GetString()!, "^[a-zA-Z0-9_]{1,64}$")
                    ? code.GetString()! : "ProviderNotice").ToArray();
            return new Itinerary(route.Sections.Select(s => new RouteSection(
                [.. s.Geometry.Select(p => new Position(p.Latitude, p.Longitude, p.ElevationMeters))],
                s.LengthMeters, s.Duration,
                [.. s.Spans.Select(a => new RoadSpan(a.Offset, a.Duration, a.SegmentRef, a.Attributes, a.LengthMeters))]))
                .ToArray(), missingStop || !routes.UnblockedRoutes.Contains(route),
                missingStop ? [.. notices, "MissingStopoverSection"] : notices)
            { Restrictions = Restrictions(route) };
        }).ToArray();
    }

    // O TCC não trata restrição ao veículo. A rota mostra o risco, mas não pode ser programada.
    internal static RouteRestriction[]? Restrictions(TruckRoute route)
    {
        var found = new List<RouteRestriction>();
        double passed = 0;
        foreach (var section in route.Sections)
        {
            var geometry = section.Geometry.Select(p => new Position(p.Latitude, p.Longitude)).ToArray();
            var along = new double[geometry.Length];
            for (int i = 1; i < geometry.Length; i++) along[i] = along[i - 1] + RouteSegmenter.Distance(geometry[i - 1], geometry[i]);
            for (int n = 0; n < section.Notices.Length; n++)
            {
                var notice = section.Notices[n];
                if (!notice.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String ||
                    code.GetString() != "violatedVehicleRestriction") continue;
                var (limits, timed) = Limits(notice);
                int before = found.Count;
                for (int s = 0; s < section.Spans.Length; s++)
                {
                    if (!section.Spans[s].Details.TryGetProperty("notices", out var refs) ||
                        !refs.EnumerateArray().Any(r => r.GetInt32() == n)) continue;
                    int first = section.Spans[s].Offset;
                    int last = s + 1 < section.Spans.Length ? section.Spans[s + 1].Offset : geometry.Length - 1;
                    double start = passed + along[first], meters = along[last] - along[first];
                    if (found.Count > before && Math.Abs(found[^1].StartMeters + found[^1].Meters - start) < 1)
                        found[^1] = found[^1] with { Meters = found[^1].Meters + meters };
                    else found.Add(new(geometry[first], start, meters, limits, timed));
                }
                if (found.Count == before) found.Add(new(geometry[0], passed, 0, limits, timed));
            }
            passed += along[^1];
        }
        return found.Count == 0 ? null : [.. found];
    }

    private static (string[] Limits, bool TimeDependent) Limits(JsonElement notice)
    {
        var limits = new List<string>();
        bool timed = false;
        if (!notice.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array) return ([], false);
        foreach (var detail in details.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.Object))
        {
            timed |= detail.TryGetProperty("timeDependent", out var flag) && flag.ValueKind == JsonValueKind.True;
            void Limit(string field, string name, double divisor, string unit)
            {
                if (detail.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number)
                    limits.Add(string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"{name} até {value.GetDouble() / divisor:0.##} {unit}"));
            }
            Limit("maxGrossWeight", "peso bruto", 1000, "t");
            Limit("maxHeight", "altura", 100, "m");
            Limit("maxWidth", "largura", 100, "m");
            Limit("maxLength", "comprimento", 100, "m");
        }
        return ([.. limits.Distinct()], timed);
    }

    // Com paradas, só a chegada é conhecida. A HERE precisa da partida, que é estimada aqui.
    internal static DateTimeOffset Departure(AnalysisInput input, DateTimeOffset now)
    {
        if (!input.WithStops) return input.Planned;
        var points = new[] { input.Origin }.Concat(input.Via ?? []).Append(input.Destination).ToArray();
        var hours = points.Zip(points.Skip(1), RouteSegmenter.Distance).Sum() * RoadFactor / 1000 / AverageKph;
        var pieces = Math.Max(1, (int)Math.Ceiling(hours));
        var journey = DrivingSchedule.WithStops(input.Planned, now,
            Enumerable.Repeat(TimeSpan.FromHours(Math.Max(hours / pieces, 1d / 3600)), pieces), input.Meal,
            TimeSpan.FromHours(input.DailyHours));
        var departure = journey.Departure ?? input.Planned - TimeSpan.FromHours(hours);
        return departure > now ? departure : now;
    }

    private static bool VisitsStops(TruckRoute route, Position[] stops)
    {
        if (stops.Length == 0) return true;
        if (route.Sections.Length != stops.Length + 1) return false;
        return stops.Select((stop, i) =>
            Same(route.Sections[i].OriginalArrival, route.Sections[i].Geometry[^1], stop) &&
            (route.Sections[i].OriginalArrival != null && route.Sections[i + 1].OriginalDeparture == null ||
             Same(route.Sections[i + 1].OriginalDeparture, route.Sections[i + 1].Geometry[0], stop))).All(x => x);

        static bool Same(Vertex? original, Vertex reached, Position stop) => original is { } v
            ? Math.Abs(v.Latitude - stop.Latitude) <= .00001 && Math.Abs(v.Longitude - stop.Longitude) <= .00001
            : RouteSegmenter.Distance(new(reached.Latitude, reached.Longitude), new(stop.Latitude, stop.Longitude)) <= StopToleranceMeters;
    }
}
