namespace RouteCast.Domain.Risk;

public sealed record WeatherConditions(
    decimal? PrecipitationMmPerHour, decimal? WindSpeedKph, decimal? VisibilityMeters,
    decimal? TemperatureCelsius, decimal? WindGustKph = null,
    OfficialWeatherWarning? OfficialWarning = null);

public sealed record VehicleRiskProfile(VehicleBodyType BodyType, bool IsHighVehicle);

public sealed record CargoRiskProfile(
    SensitivityLevel RainSensitivity, SensitivityLevel TemperatureSensitivity,
    SensitivityLevel VibrationSensitivity, decimal? UpperTemperatureLimitCelsius = null,
    decimal? LowerTemperatureLimitCelsius = null)
{
    public bool IsValid() => Enum.IsDefined(RainSensitivity) && Enum.IsDefined(TemperatureSensitivity)
        && Enum.IsDefined(VibrationSensitivity)
        && !(LowerTemperatureLimitCelsius >= UpperTemperatureLimitCelsius)
        && !(LowerTemperatureLimitCelsius < -273.15m || UpperTemperatureLimitCelsius < -273.15m)
        && !(UpperTemperatureLimitCelsius > decimal.MaxValue - 5)
        && (TemperatureSensitivity == SensitivityLevel.Low ||
            UpperTemperatureLimitCelsius.HasValue || LowerTemperatureLimitCelsius.HasValue);
}

public sealed record SegmentRiskInput(
    WeatherConditions Weather, RoadType? Road, VehicleRiskProfile Vehicle, CargoRiskProfile Cargo);

public sealed record SegmentRiskExposure(
    RiskLevel RiskLevel, TimeSpan DrivingDuration, bool IsComplete = true);
