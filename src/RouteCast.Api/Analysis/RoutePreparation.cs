using RouteCast.Domain.Routing;
using RouteCast.Domain.Weather;

namespace RouteCast.Api.Analysis;

internal sealed record TimeOption(DepartureCandidate Schedule, WeatherSample[] Samples, RouteSampling Grid);
internal sealed record PreparedRoute(Itinerary Route, SegmentedRoute Path, TimeOption[] Options);

internal static class RoutePreparation
{
    private static readonly TimeSpan MaxDriving = TimeSpan.FromDays(7);

    public static PreparedRoute Prepare(Itinerary route, AnalysisInput input, DateTimeOffset reference, int maxVertices)
    {
        PreparedRoute Rejected(string notice) =>
            new(route with { Blocked = true, Notices = [.. route.Notices.Append(notice).Distinct()] }, new([], 0, 0, []), []);
        if (route.Sections.Sum(s => (long)s.Geometry.Length) > maxVertices) return Rejected("TooManyVertices");
        SegmentedRoute path;
        try { path = RouteSegmenter.Split(route.Sections); }
        catch (ArgumentException) { return Rejected("InvalidSectionGeometryOrTiming"); }

        if (route.Sections.Sum(s => s.Duration.TotalDays) > MaxDriving.TotalDays) return new(route, path, []);
        var durations = path.Segments.Select(s => s.Duration);
        IEnumerable<DepartureCandidate> schedules;
        if (input.WithStops)
        {
            var journey = DrivingSchedule.WithStops(input.Planned, reference, durations, input.Meal, TimeSpan.FromHours(input.DailyHours));
            if (journey.Status == JourneyStatus.BeyondSevenDays) return new(route, path, []);
            schedules = DepartureCandidates.From(journey, reference, input.WindowHours);
        }
        else schedules = DepartureCandidates.From(DrivingSchedule.WithoutStops(input.Planned, durations), reference, input.WindowHours);

        var grid = new RouteSampling(path.Segments, dense: false, triple: true, refined: HybridSampling.Refine(route.Sections, path));
        return new(route, path, schedules.Select(s =>
            new TimeOption(s, !s.Feasible ? [] : grid.Samples(s).ToArray(), grid)).ToArray());
    }
}
