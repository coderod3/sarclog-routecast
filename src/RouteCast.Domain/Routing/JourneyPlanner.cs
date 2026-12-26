using System.Collections.Immutable;

namespace RouteCast.Domain.Routing;

public enum JourneyActivity { Driving, Break, Meal, DailyRest }
public enum JourneyStatus { Feasible, DepartureInPast, BeyondSevenDays }

public sealed record JourneyEvent(JourneyActivity Activity, int SegmentIndex, TimeSpan DrivingOffset,
    DateTimeOffset Start, DateTimeOffset End);

public sealed record JourneyPlan(JourneyStatus Status, DateTimeOffset? Departure, DateTimeOffset DesiredArrival,
    ImmutableArray<Passage> Passages, ImmutableArray<JourneyEvent> Events, bool MealRequested,
    TimeSpan RequestedDailyLimit, TimeSpan EffectiveDailyLimit)
{
    public bool LimitedByDailyRest => RequestedDailyLimit > EffectiveDailyLimit;
    public IEnumerable<JourneyEvent> DrivingEvents => Events.Where(e => e.Activity == JourneyActivity.Driving);
    public TimeSpan DrivingDuration => TimeSpan.FromTicks(DrivingEvents.Sum(e => (e.End - e.Start).Ticks));

    public bool MealUnscheduled => MealRequested && !Events.Any(e => e.Activity == JourneyActivity.Meal);
    public string Advisory => "O gestor deve confirmar o descanso anterior e a disponibilidade do motorista. " +
        "Espera, carga e descarga não foram estimadas.";
}

internal static class JourneyPlanner
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BreakAt = DrivingSchedule.ContinuousLimit - Margin;
    private static readonly TimeSpan Rest = TimeSpan.FromHours(11);
    private static readonly TimeSpan Window = TimeSpan.FromDays(1);
    private static readonly TimeSpan Horizon = TimeSpan.FromDays(7);

    public static JourneyPlan Plan(DateTimeOffset arrival, DateTimeOffset reference,
        IEnumerable<TimeSpan> durations, bool includeMeal, TimeSpan dailyLimit, int maxSegments)
    {
        ArgumentNullException.ThrowIfNull(durations);
        if (maxSegments <= 0) throw new ArgumentOutOfRangeException(nameof(maxSegments));
        if (dailyLimit <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(dailyLimit));
        var budget = Min(dailyLimit, Window - Rest);
        var input = new List<TimeSpan>();
        foreach (var duration in durations)
        {
            if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(durations));
            if (input.Count == maxSegments) throw new ArgumentException("Segment capacity exceeded.", nameof(durations));
            input.Add(duration);
        }
        var remaining = TimeSpan.Zero;
        foreach (var part in input)
        {
            if (part > Horizon - remaining) return BeyondHorizon();
            remaining += part;
        }
        var elapsed = TimeSpan.Zero;
        var duty = TimeSpan.Zero;
        var continuous = TimeSpan.Zero;
        bool mealPending = includeMeal;
        var timeline = new List<(JourneyActivity Activity, int Segment, TimeSpan Offset, TimeSpan Start, TimeSpan End)>();
        var passages = new List<(TimeSpan Start, TimeSpan End)>();

        foreach (var duration in input)
        {
            if (duration > Horizon - elapsed) return BeyondHorizon();
            var offset = TimeSpan.Zero;
            var entry = elapsed;
            while (offset < duration)
            {
                var pause = TimeSpan.FromMinutes(mealPending ? 60 : 30);
                bool needsBreak = continuous >= BreakAt && continuous + remaining >= DrivingSchedule.ContinuousLimit;
                if (duty == budget || needsBreak)
                {
                    bool rest = budget - duty <= pause + Margin;
                    var activity = rest ? JourneyActivity.DailyRest :
                        mealPending ? JourneyActivity.Meal : JourneyActivity.Break;
                    var stop = rest ? Rest : pause;
                    if (stop > Horizon - elapsed) return BeyondHorizon();
                    var previous = timeline[^1];
                    timeline.Add((activity, previous.Segment, previous.Offset + (previous.End - previous.Start),
                        elapsed, elapsed + stop));
                    elapsed += stop;
                    duty = rest ? TimeSpan.Zero : duty + stop;
                    continuous = TimeSpan.Zero;
                    if (activity == JourneyActivity.Meal) mealPending = false;
                }

                if (offset == TimeSpan.Zero) entry = elapsed;
                var room = continuous + remaining >= DrivingSchedule.ContinuousLimit
                    ? BreakAt - continuous : remaining;
                var drive = Min(duration - offset, Min(budget - duty, room));
                if (drive > Horizon - elapsed) return BeyondHorizon();
                timeline.Add((JourneyActivity.Driving, passages.Count, offset, elapsed, elapsed + drive));
                elapsed += drive;
                offset += drive;
                remaining -= drive;
                continuous += drive;
                duty += drive;
            }
            passages.Add((entry, elapsed));
        }
        if (passages.Count == 0) throw new ArgumentException("Empty itinerary.", nameof(durations));

        if (elapsed.Ticks > Math.Min(arrival.Ticks, arrival.UtcTicks))
            throw new ArgumentOutOfRangeException(nameof(arrival), "Departure outside representable range.");
        var departure = arrival - elapsed;
        return new(departure < reference ? JourneyStatus.DepartureInPast : JourneyStatus.Feasible,
            departure, arrival, [.. passages.Select(p => new Passage(departure + p.Start, departure + p.End))],
            [.. timeline.Select(e => new JourneyEvent(e.Activity, e.Segment, e.Offset,
                departure + e.Start, departure + e.End))], includeMeal, dailyLimit, budget);

        JourneyPlan BeyondHorizon() => new(JourneyStatus.BeyondSevenDays, null, arrival, [], [], includeMeal, dailyLimit, budget);
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
