namespace RouteCast.Domain.Risk;

public static class RouteRiskCalculator
{
    public static RouteRiskResult Calculate(IEnumerable<SegmentRiskExposure> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var maximum = RiskLevel.Low;
        var total = TimeSpan.Zero;
        var exposed = TimeSpan.Zero;
        var complete = true;
        foreach (var segment in segments)
        {
            ArgumentNullException.ThrowIfNull(segment);
            if (!Enum.IsDefined(segment.RiskLevel) || segment.DrivingDuration <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(segments), segment, "Invalid level or driving duration.");
            total += segment.DrivingDuration;
            if (segment.RiskLevel >= RiskLevel.Moderate)
                exposed += segment.DrivingDuration;
            if (segment.RiskLevel > maximum)
                maximum = segment.RiskLevel;
            complete &= segment.IsComplete;
        }

        if (total == TimeSpan.Zero)
            throw new ArgumentException("At least one driving segment is required.", nameof(segments));
        return new(maximum, total, exposed, complete);
    }
}
