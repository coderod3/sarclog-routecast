using Xunit;
using RouteCast.Domain.Risk;
using static RouteCast.Domain.Risk.RiskLevel;
using static RouteCast.Domain.Risk.RoadType;
using static RouteCast.Domain.Risk.VehicleBodyType;
using S = RouteCast.Domain.Risk.SensitivityLevel;
using Warning = RouteCast.Domain.Risk.OfficialWeatherWarning;

namespace RouteCast.Domain.Tests.Risk;

public class SegmentRiskCalculatorTests
{
    private static readonly CargoRiskProfile General = new(S.Low, S.Low, S.Low);
    private static readonly CargoRiskProfile Refrigerated = new(S.Medium, S.Medium, S.Low, 35);
    private static readonly CargoRiskProfile Livestock = new(S.Medium, S.High, S.Medium, 30, 5);
    private static readonly CargoRiskProfile Grain = new(S.High, S.Low, S.Low);
    private static readonly CargoRiskProfile Fragile = new(S.Medium, S.Low, S.High);
    private static readonly WeatherConditions Clear = new(0, 0, 2500, 20, 0, Warning.None);

    private static SegmentRiskResult Risk(WeatherConditions? weather = null, RoadType road = Divided,
        CargoRiskProfile? cargo = null, VehicleBodyType body = Closed, bool tall = false) =>
        SegmentRiskCalculator.Calculate(new(weather ?? Clear, road, new(body, tall), cargo ?? General));

    [Theory]
    [InlineData(250, Low, Moderate)]
    [InlineData(1000, Moderate, High)]
    [InlineData(3000, High, Critical)]
    public void RainThresholds(int hundredths, RiskLevel below, RiskLevel at)
    {
        RiskLevel Rain(decimal amount) => Risk(Clear with { PrecipitationMmPerHour = amount }).Precipitation!.Level;
        var limit = hundredths / 100m;
        Assert.Equal(below, Rain(limit - .01m));
        Assert.Equal(at, Rain(limit));
        Assert.Equal(at, Rain(limit + .01m));
    }

    [Theory]
    [InlineData(40, Low, Moderate)]
    [InlineData(61, Moderate, High)]
    [InlineData(100, High, Critical)]
    public void WindThresholds(int limit, RiskLevel below, RiskLevel at)
    {
        foreach (var (value, level) in new[] { (limit - .01m, below), (limit + 0m, at), (limit + .01m, at) })
        {
            Assert.Equal(level, Risk(Clear with { WindSpeedKph = value }).Wind!.Level);
            Assert.Equal(level, Risk(Clear with { WindGustKph = value }).Wind!.Level);
        }
        Assert.Equal(High, Risk(Clear with { WindSpeedKph = 45, WindGustKph = 65 }).Wind!.Level);
    }

    [Theory]
    [InlineData(200, Critical, High)]
    [InlineData(1000, High, Moderate)]
    [InlineData(2000, Moderate, Low)]
    public void VisibilityThresholds(int limit, RiskLevel below, RiskLevel at)
    {
        RiskLevel Sight(decimal meters) => Risk(Clear with { VisibilityMeters = meters }).Visibility!.Level;
        Assert.Equal(below, Sight(limit - .01m));
        Assert.Equal(at, Sight(limit));
        Assert.Equal(at, Sight(limit + .01m));
    }

    [Theory]
    [InlineData(0, Critical, Critical, High)]
    [InlineData(5, High, High, Moderate)]
    [InlineData(7, Moderate, Moderate, Low)]
    [InlineData(28, Low, Moderate, Moderate)]
    [InlineData(30, Moderate, High, High)]
    [InlineData(35, High, Critical, Critical)]
    public void ThermalThresholds(int limit, RiskLevel below, RiskLevel at, RiskLevel above)
    {
        var cargo = Livestock with { TemperatureSensitivity = S.Medium };
        RiskLevel Heat(decimal t) => Risk(Clear with { TemperatureCelsius = t }, cargo: cargo).Temperature!.Level;
        Assert.Equal(below, Heat(limit - .01m));
        Assert.Equal(at, Heat(limit));
        Assert.Equal(above, Heat(limit + .01m));
    }

    [Theory]
    [InlineData(20, Low)]
    [InlineData(28, High)]
    [InlineData(5, Critical)]
    [InlineData(-2, Critical)]
    public void DB002_HighSensitivityRequiresInitialRisk(int temperature, RiskLevel expected)
    {
        var weather = Clear with { TemperatureCelsius = temperature };
        Assert.Equal(expected, Risk(weather, cargo: Livestock).Temperature!.Level);
        Assert.Null(Risk(weather, cargo: General).Temperature);
        Assert.Equal(Low, Risk(weather, cargo: Refrigerated).Temperature!.Level);
    }

    [Fact]
    public void TemperatureUsesStrongerLimit()
    {
        var cargo = Refrigerated with { LowerTemperatureLimitCelsius = 34 };
        Assert.Equal(High, Risk(Clear with { TemperatureCelsius = 34 }, cargo: cargo).Temperature!.Level);
        Assert.Equal(High, Risk(Clear with { TemperatureCelsius = 35 }, cargo: Refrigerated).Temperature!.Level);
    }

    [Theory]
    [InlineData(Divided, Moderate, Moderate, Low)]
    [InlineData(SingleCarriageway, High, High, Low)]
    [InlineData(Mountain, High, Moderate, Low)]
    [InlineData(Unpaved, Moderate, Moderate, High)]
    public void RoadAdjustments(RoadType road, RiskLevel rain, RiskLevel sight, RiskLevel minimum)
    {
        var r = Risk(Clear with { PrecipitationMmPerHour = 3, VisibilityMeters = 1500 }, road);
        Assert.Equal(rain, r.Precipitation!.Level);
        Assert.Equal(sight, r.Visibility!.Level);
        Assert.Equal(minimum, r.RoadMinimum);
        Assert.Equal(road == Unpaved ? Moderate : Low, Risk(road: road).OverallLevel);
    }

    [Theory]
    [InlineData(Open, true, High, Moderate)]
    [InlineData(Closed, true, Moderate, High)]
    [InlineData(TarpCovered, true, Moderate, High)]
    [InlineData(Closed, false, Moderate, Moderate)]
    public void BodyAdjustments(VehicleBodyType body, bool tall, RiskLevel rain, RiskLevel wind)
    {
        var weather = Clear with { PrecipitationMmPerHour = 3, WindGustKph = 45 };
        var r = Risk(weather, Divided, Refrigerated, body, tall);
        Assert.Equal(rain, r.Precipitation!.Level);
        Assert.Equal(wind, r.Wind!.Level);
        Assert.Equal(Moderate, Risk(weather, body: body).Precipitation!.Level);
        Assert.Equal(Low, Risk(Clear, SingleCarriageway, Grain, body, tall).OverallLevel);
    }

    [Theory]
    [InlineData(3, High, 1)]
    [InlineData(10, Critical, 1)]
    [InlineData(30, Critical, 0)]
    public void RainAdjustmentsDoNotStack(int amount, RiskLevel expected, int increment)
    {
        var weather = Clear with { PrecipitationMmPerHour = amount };
        var rain = Risk(weather, Mountain, Grain, Open).Precipitation!;
        Assert.Equal(expected, rain.Level);
        Assert.Equal(expected, Risk(weather, cargo: Grain).Precipitation!.Level);
        Assert.Equal(increment, rain.AppliedIncrement);
        Assert.Equal(AdjustmentReason.Mountain | AdjustmentReason.OpenBody | AdjustmentReason.SensitiveCargo,
            rain.Reasons);
    }

    [Theory]
    [InlineData(Unpaved, High, Moderate)]
    [InlineData(SingleCarriageway, Moderate, Low)]
    [InlineData(Mountain, Moderate, Low)]
    [InlineData(Divided, Low, Low)]
    public void Vibration(RoadType road, RiskLevel fragile, RiskLevel livestock)
    {
        Assert.Equal(fragile, Risk(Clear, road, Fragile).VibrationMinimum);
        Assert.Equal(fragile, Risk(Clear, road, Fragile).OverallLevel);
        Assert.Equal(livestock, Risk(Clear, road, Livestock).VibrationMinimum);
        Assert.Equal(Low, Risk(Clear, road, Grain).VibrationMinimum);
    }

    [Theory]
    [InlineData(Warning.None, Low)]
    [InlineData(Warning.Yellow, Moderate)]
    [InlineData(Warning.Orange, High)]
    [InlineData(Warning.Red, Critical)]
    public void KnownWarnings(Warning warning, RiskLevel expected)
    {
        var result = Risk(Clear with { OfficialWarning = warning });
        Assert.Equal(expected, result.Warning);
        Assert.Equal(expected, result.OverallLevel);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public void UnknownDataStaysUnknown()
    {
        var result = Risk(Clear with { OfficialWarning = null, WindGustKph = null });
        Assert.Null(result.Warning);
        Assert.True(result.UnknownWarning);
        Assert.True(result.MissingGust);
        Assert.False(result.IsComplete);
        Assert.False(RouteRiskCalculator.Calculate([result.ForDriving(TimeSpan.FromMinutes(1))]).IsComplete);
        Assert.Equal(High, Risk(Clear with { WindSpeedKph = 65, WindGustKph = null }).Wind!.Level);
    }

    [Fact]
    public void MaximumIsDeterministic()
    {
        var weather = new WeatherConditions(3, 45, 1500, 35, 41, Warning.Yellow);
        var result = Risk(weather, cargo: Refrigerated);
        Assert.Equal(High, result.OverallLevel);
        Assert.Equal(result, Risk(weather, cargo: Refrigerated));
        Assert.Equal(Moderate, Risk(weather, cargo: Fragile).OverallLevel);
    }

    [Fact]
    public void RejectInvalidInputs()
    {
        foreach (var weather in new[] { Clear with { PrecipitationMmPerHour = -1 },
            Clear with { WindSpeedKph = -1 }, Clear with { WindGustKph = -1 },
            Clear with { VisibilityMeters = -1 }, Clear with { OfficialWarning = (Warning)4 } })
            Assert.Throws<ArgumentOutOfRangeException>(() => Risk(weather));
        Assert.Throws<ArgumentOutOfRangeException>(() => Risk(road: (RoadType)9));
        Assert.Throws<ArgumentOutOfRangeException>(() => Risk(body: (VehicleBodyType)9));
        foreach (var cargo in new[] { General with { RainSensitivity = (S)9 },
            General with { TemperatureSensitivity = (S)9 }, General with { VibrationSensitivity = (S)9 } })
            Assert.Throws<ArgumentOutOfRangeException>(() => Risk(cargo: cargo));
        Assert.Throws<ArgumentException>(() => Risk(cargo: Refrigerated with { UpperTemperatureLimitCelsius = null }));
        Assert.Throws<ArgumentException>(() => Risk(cargo: Livestock with { LowerTemperatureLimitCelsius = 31 }));
        Assert.Throws<ArgumentNullException>(() => SegmentRiskCalculator.Calculate(new(null!, SingleCarriageway, new(Open, false), General)));
    }
}
