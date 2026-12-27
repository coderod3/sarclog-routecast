using NetTopologySuite.Geometries;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using Position = RouteCast.Domain.Routing.Position;

namespace RouteCast.Api.Connections;

internal sealed record RouteEvidence(Exposure[] Route, Halt[] Stops)
{
    private const double SpacingMeters = 200;
    private const int Wgs84 = 4326;

    public static RouteEvidence? From(IEnumerable<(TimeSpan Driving, RoadClassification Road, ForecastResult[] Forecasts)> segments,
        IEnumerable<Halt> stops)
    {
        var route = new List<Exposure>();
        foreach (var (driving, road, forecasts) in segments)
        {
            if (road.Type is not { } type || forecasts.Length == 0 || !forecasts.All(f => f.EssentialComplete)) return null;
            route.Add(new(driving, type, [.. forecasts.Select(f => f.Conditions()).Distinct()]));
        }
        return route.Count == 0 ? null : new([.. route], [.. stops]);
    }

    public static RouteEvidence? From(CandidateReport candidate) => !candidate.ApprovalEvidence ? null
        : From(candidate.Segments.Select(s => (s.Driving, s.Road, s.Forecasts)), candidate.Stops.Select(s => new Halt(s.Start, s.End)));

    // A medida M de cada vértice guarda os segundos de direção desde a partida.
    public static LineString Trace(Itinerary itinerary)
    {
        var vertices = new List<Coordinate>();
        double elapsed = 0;
        foreach (var segment in RouteSegmenter.Split(itinerary.Sections).Segments)
        {
            double pending = vertices.Count == 0 ? SpacingMeters : 0, walked = 0;
            for (int i = 0; i < segment.Geometry.Length; i++)
            {
                if (i > 0)
                {
                    var step = RouteSegmenter.Distance(segment.Geometry[i - 1], segment.Geometry[i]);
                    walked += step;
                    pending += step;
                }
                if (pending < SpacingMeters && i < segment.Geometry.Length - 1) continue;
                pending = 0;
                vertices.Add(new CoordinateM(segment.Geometry[i].Longitude, segment.Geometry[i].Latitude,
                    elapsed + segment.Duration.TotalSeconds * Math.Min(1, walked / segment.GeometryMeters)));
            }
            elapsed += segment.Duration.TotalSeconds;
        }
        return new([.. vertices]) { SRID = Wgs84 };
    }

    public static Point At(Position position) => new(position.Longitude, position.Latitude) { SRID = Wgs84 };
}
