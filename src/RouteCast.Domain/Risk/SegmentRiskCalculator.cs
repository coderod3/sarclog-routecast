using static RouteCast.Domain.Risk.RiskLevel;
using static RouteCast.Domain.Risk.AdjustmentReason;

namespace RouteCast.Domain.Risk;

public static class SegmentRiskCalculator
{
    private static RiskLevel Rain(decimal value) =>
        value switch { >= 30 => Critical, >= 10 => High, >= 2.5m => Moderate, _ => Low };
    private static RiskLevel? Wind(WeatherConditions weather) =>
        new[] { weather.WindSpeedKph, weather.WindGustKph }.Max() switch
        { null => null, >= 100 => Critical, >= 61 => High, >= 40 => Moderate, _ => Low };
    private static RiskLevel? RainLevel(WeatherConditions w) =>
        w.PrecipitationMmPerHour is decimal rain ? Rain(rain) : null;
    private static RiskLevel? SightLevel(WeatherConditions w) =>
        w.VisibilityMeters switch { null => null, < 200 => Critical, < 1000 => High, < 2000 => Moderate, _ => Low };

    public static RiskLevel? MeteorologicalPeak(WeatherConditions weather, CargoRiskProfile cargo) =>
        new[] { RainLevel(weather), Wind(weather), SightLevel(weather),
            ThermalRisk(weather.TemperatureCelsius, cargo)?.Level }.Max();

    public static SegmentRiskResult Calculate(SegmentRiskInput input, RoadType[]? plausible = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var (weather, road, vehicle, cargo) = input;
        if (road == null && plausible is [var only]) road = only;
        Validate(weather, road, vehicle, cargo);

        var uncertain = road == null && plausible is { Length: > 0 };
        bool sharedRain = uncertain && plausible!.All(r => r is RoadType.SingleCarriageway or RoadType.Mountain);
        var rain = weather.PrecipitationMmPerHour is decimal amount ? RainRisk(amount, road, vehicle, cargo, sharedRain) : null;
        var windLevel = Wind(weather);
        var wind = windLevel == null ? null : new FactorRisk(windLevel.Value,
            windLevel > Low && vehicle.IsHighVehicle && vehicle.BodyType != VehicleBodyType.Open
                ? HighClosedVehicle : None);
        var sight = SightLevel(weather);
        var visibility = sight == null ? null : new FactorRisk(sight.Value, sight > Low && road == RoadType.SingleCarriageway ? SingleRoad : None);
        var temperature = ThermalRisk(weather.TemperatureCelsius, cargo);
        RiskLevel? warning = weather.OfficialWarning switch
        {
            null => null,
            OfficialWeatherWarning.None => Low,
            OfficialWeatherWarning.Yellow => Moderate,
            OfficialWeatherWarning.Orange => High,
            OfficialWeatherWarning.Red => Critical,
            _ => throw new ArgumentOutOfRangeException(nameof(weather.OfficialWarning))
        };

        var minimum = road != RoadType.Unpaved ? Low : rain?.Initial > Low ? High : Moderate;
        RiskLevel Vibration(RoadType? type) => (type, cargo.VibrationSensitivity) switch
        {
            (RoadType.Unpaved, SensitivityLevel.High) => High,
            (RoadType.Unpaved, SensitivityLevel.Medium) => Moderate,
            (RoadType.SingleCarriageway or RoadType.Mountain, SensitivityLevel.High) => Moderate,
            _ => Low
        };

        var vibration = uncertain ? plausible!.Min(r => Vibration(r)) : Vibration(road);
        var overall = new[] { rain?.Level, wind?.Level, visibility?.Level, temperature?.Level,
            warning, minimum > Low ? minimum : (RiskLevel?)null, vibration > Low ? vibration : null }.Max();
        return new(rain, wind, visibility, temperature, warning, minimum, vibration,
            overall, weather.WindGustKph is null, warning is null, rain == null || weather.WindSpeedKph == null ||
            visibility == null || cargo.TemperatureSensitivity != SensitivityLevel.Low && temperature == null);
    }

    private static FactorRisk RainRisk(decimal value, RoadType? road, VehicleRiskProfile vehicle, CargoRiskProfile cargo, bool sharedRain)
    {
        var initial = Rain(value);
        if (initial == Low) return new(Low);

        var reasons = road switch
        {
            RoadType.SingleCarriageway => SingleRoad,
            RoadType.Mountain => Mountain,
            null when sharedRain => SharedRoadCondition,
            _ => None
        };
        if (vehicle.BodyType == VehicleBodyType.Open && cargo.RainSensitivity >= SensitivityLevel.Medium)
            reasons |= OpenBody;
        if (cargo.RainSensitivity == SensitivityLevel.High)
            reasons |= SensitiveCargo;
        return new(initial, reasons);
    }

    private static FactorRisk? ThermalRisk(decimal? value, CargoRiskProfile cargo)
    {
        if (value == null || cargo.TemperatureSensitivity == SensitivityLevel.Low) return null;

        var level = Low;
        if (cargo.UpperTemperatureLimitCelsius is decimal upper)
            level = value >= upper + 5 ? Critical : value >= upper ? High : value >= upper - 2 ? Moderate : Low;
        if (cargo.LowerTemperatureLimitCelsius is decimal lower)
        {
            var cold = value <= lower - 5 ? Critical : value <= lower ? High : value <= lower + 2 ? Moderate : Low;
            if (cold > level) level = cold;
        }

        // Regra provisória: a sensibilidade alta só agrava um risco de temperatura já presente.
        return new(level, level > Low && cargo.TemperatureSensitivity == SensitivityLevel.High
            ? SensitiveCargo : None);
    }

    private static void Validate(WeatherConditions weather, RoadType? road, VehicleRiskProfile vehicle, CargoRiskProfile cargo)
    {
        ArgumentNullException.ThrowIfNull(weather);
        ArgumentNullException.ThrowIfNull(vehicle);
        ArgumentNullException.ThrowIfNull(cargo);
        if (weather.PrecipitationMmPerHour < 0 || weather.WindSpeedKph < 0 ||
            weather.WindGustKph < 0 || weather.VisibilityMeters < 0)
            throw new ArgumentOutOfRangeException(nameof(weather));
        if (road.HasValue && !Enum.IsDefined(road.Value)) throw new ArgumentOutOfRangeException(nameof(road));
        if (!Enum.IsDefined(vehicle.BodyType)) throw new ArgumentOutOfRangeException(nameof(vehicle));
        if (!Enum.IsDefined(cargo.RainSensitivity) || !Enum.IsDefined(cargo.TemperatureSensitivity)
            || !Enum.IsDefined(cargo.VibrationSensitivity))
            throw new ArgumentOutOfRangeException(nameof(cargo));
        if (!cargo.IsValid()) throw new ArgumentException("Invalid temperature limits.", nameof(cargo));
    }
}
