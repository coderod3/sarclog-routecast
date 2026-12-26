namespace RouteCast.Domain.Risk;

public sealed record ObservedRisk(RiskLevel? Maximum, TimeSpan Driving, TimeSpan Exposed, decimal? Index)
{
    public static ObservedRisk Aggregate(IEnumerable<(TimeSpan Duration, RiskLevel? Level)> segments)
    {
        var rows = segments.ToArray();
        if (rows.Length == 0) return new(null, default, default, null);
        var route = RouteRiskCalculator.Calculate(rows.Select(s =>
            new SegmentRiskExposure(s.Level ?? RiskLevel.Low, s.Duration, s.Level.HasValue)));
        bool observed = rows.Any(s => s.Level.HasValue);
        return new(observed ? route.MaximumLevel : null, route.TotalDrivingDuration, route.ExposedDrivingDuration,
            observed ? route.RiskIndex : null);
    }
}
