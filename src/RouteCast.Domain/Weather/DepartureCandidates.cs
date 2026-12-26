using System.Collections.Immutable;
using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Weather;

public sealed record DepartureCandidate(DateTimeOffset Departure, DateTimeOffset Arrival, TimeSpan Shift,
    bool Feasible, ImmutableArray<JourneyEvent> Events);

public static class DepartureCandidates
{
    public static IEnumerable<DepartureCandidate> From(DrivingSchedule schedule, DateTimeOffset reference,
        int windowHours = 6, int stepHours = 1) =>
        Generate(schedule.Passages[0].Start, schedule.Arrival, reference,
            [.. schedule.Passages.Select((p, i) => new JourneyEvent(JourneyActivity.Driving, i,
                TimeSpan.Zero, p.Start, p.End))], false, windowHours, stepHours);

    public static IEnumerable<DepartureCandidate> From(JourneyPlan plan, DateTimeOffset reference,
        int windowHours = 6, int stepHours = 1) =>
        Generate(plan.Departure ?? throw new ArgumentException("No departure."), plan.DesiredArrival,
            reference, plan.Events, true, windowHours, stepHours);

    private static IEnumerable<DepartureCandidate> Generate(DateTimeOffset departure, DateTimeOffset arrival,
        DateTimeOffset reference, ImmutableArray<JourneyEvent> events, bool withStops, int window, int step)
    {
        if (window < 0 || step <= 0) throw new ArgumentOutOfRangeException();
        long extent = (long)(window / step) * step;
        for (long offset = -extent; offset <= (withStops ? 0 : extent); offset += step)
        {
            var shift = TimeSpan.FromHours(offset);
            yield return new(departure + shift, arrival + shift, shift, departure + shift >= reference,
                [.. events.Select(e => e with { Start = e.Start + shift, End = e.End + shift })]);
        }
    }
}
