namespace RouteCast.Domain.Planning;

public readonly record struct Period(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Overlaps(Period other) => Start < other.End && other.Start < End;

    public static Period Of(DateTimeOffset departure, DateTimeOffset arrival, DateTimeOffset? started, DateTimeOffset now)
    {
        if (started is not { } start) return new(departure, arrival);
        var expected = Operations.Shift(arrival, departure, start);
        return new(start, expected > now ? expected : now);
    }
}

public static class Availability
{
    public static int Peak(Period wanted, IEnumerable<Period> taken)
    {
        var busy = taken.Where(wanted.Overlaps).ToArray();
        return busy.Select(p => p.Start < wanted.Start ? wanted.Start : p.Start)
            .Select(at => busy.Count(p => p.Start <= at && at < p.End)).DefaultIfEmpty(0).Max();
    }

    public static bool Fits(Period wanted, IEnumerable<Period> taken, int units) => Peak(wanted, taken) < units;
}
