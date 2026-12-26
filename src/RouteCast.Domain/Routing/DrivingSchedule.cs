using System.Collections.Immutable;

namespace RouteCast.Domain.Routing;

public sealed record Passage(DateTimeOffset Start, DateTimeOffset End);

public sealed record DrivingSchedule(ImmutableArray<Passage> Passages, DateTimeOffset Arrival,
    TimeSpan DrivingDuration)
{
    internal static readonly TimeSpan ContinuousLimit = TimeSpan.FromMinutes(330);
    public bool ExceedsContinuousLimit => DrivingDuration > ContinuousLimit;

    public static JourneyPlan WithStops(DateTimeOffset desiredArrival, DateTimeOffset reference,
        IEnumerable<TimeSpan> durations, bool includeMeal = false, TimeSpan? dailyLimit = null,
        int maxSegments = 100_000) =>
        JourneyPlanner.Plan(desiredArrival, reference, durations, includeMeal, dailyLimit ?? TimeSpan.FromHours(10), maxSegments);

    public static DrivingSchedule WithoutStops(DateTimeOffset departure, IEnumerable<TimeSpan> durations)
    {
        ArgumentNullException.ThrowIfNull(durations);
        var passages = ImmutableArray.CreateBuilder<Passage>();
        var current = departure;
        foreach (var duration in durations)
        {
            if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(durations));
            var end = current.Add(duration);
            passages.Add(new(current, end));
            current = end;
        }
        if (passages.Count == 0) throw new ArgumentException("Empty itinerary.", nameof(durations));
        return new(passages.ToImmutable(), current, current - departure);
    }
}
