namespace RouteCast.Domain.Risk;

public sealed record RiskEnvelope(decimal Min, decimal Max)
{
    public bool Invariant => Min == Max;

    public static RiskEnvelope? Bound(IReadOnlyList<(TimeSpan Driving, RiskLevel[] Possible)> segments)
    {
        if (segments.Count == 0 || segments.Any(s => s.Driving <= TimeSpan.Zero ||
            s.Possible.Length == 0 || s.Possible.Any(v => !Enum.IsDefined(v)))) return null;
        decimal Index(bool upper) => ObservedRisk.Aggregate(segments.Select(s =>
            (s.Driving, (RiskLevel?)(upper ? s.Possible.Max() : s.Possible.Min())))).Index!.Value;
        return new(Index(false), Index(true));
    }
}
