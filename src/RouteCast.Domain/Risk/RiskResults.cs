namespace RouteCast.Domain.Risk;

[Flags]
public enum AdjustmentReason
{
    None = 0, SingleRoad = 1, Mountain = 2, OpenBody = 4,
    SharedRoadCondition = 32, HighClosedVehicle = 8, SensitiveCargo = 16
}

public sealed record FactorRisk(RiskLevel Initial, AdjustmentReason Reasons = AdjustmentReason.None)
{
    public RiskLevel Level => Reasons == AdjustmentReason.None || Initial == RiskLevel.Critical
        ? Initial : Initial + 1;
    public int AppliedIncrement => Level - Initial;
}

public sealed record SegmentRiskResult(
    FactorRisk? Precipitation, FactorRisk? Wind, FactorRisk? Visibility, FactorRisk? Temperature,
    RiskLevel? Warning, RiskLevel RoadMinimum, RiskLevel VibrationMinimum,
    RiskLevel? OverallLevel, bool MissingGust, bool UnknownWarning, bool MissingRequired)
{
    public bool IsComplete => !MissingRequired && !MissingGust && !UnknownWarning;
    public RiskLevel? ConfirmedLevel => IsComplete ? OverallLevel : null;

    public SegmentRiskExposure ForDriving(TimeSpan duration) => new(OverallLevel ?? throw new InvalidOperationException(), duration, IsComplete);
}

public sealed record RouteRiskResult(
    RiskLevel MaximumLevel, TimeSpan TotalDrivingDuration, TimeSpan ExposedDrivingDuration,
    bool IsComplete)
{
    public decimal ExposureFraction => (decimal)ExposedDrivingDuration.Ticks / TotalDrivingDuration.Ticks;
    public decimal RiskIndex => 25m * (int)MaximumLevel
        + 24m * ExposedDrivingDuration.Ticks / TotalDrivingDuration.Ticks;
    public RiskLevel OverallLevel => MaximumLevel;
    public RiskLevel? ConfirmedLevel => IsComplete ? OverallLevel : null;
}
