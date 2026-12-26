using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class AvailableRiskTests
{
    [Theory]
    [InlineData(null, 2.5, 0, false, false, 49)]
    [InlineData(RoadType.SingleCarriageway, 2.5, 0, false, false, 74)]
    [InlineData(null, 2.5, 0, true, true, 74)]
    [InlineData(null, 0, 61, false, false, 99)]
    [InlineData(null, 30, 0, false, false, 99)]
    [InlineData(null, 0, 0, false, false, 0)]
    [InlineData(RoadType.Unpaved, 0, 0, false, false, 49)]
    [InlineData(RoadType.Unpaved, 0, 0, false, true, 74)]
    public void IndependentAdjustments(RoadType? road, decimal rain, decimal wind, bool open, bool sensitive, int expected)
    {
        var risk = SegmentRiskCalculator.Calculate(new(new(rain, wind, 5000, null), road,
            new(open ? VehicleBodyType.Open : VehicleBodyType.Closed, true),
            new(sensitive ? SensitivityLevel.High : SensitivityLevel.Low, SensitivityLevel.Low,
                sensitive ? SensitivityLevel.High : SensitivityLevel.Low)));
        Assert.True(risk.MissingGust && risk.UnknownWarning);
        Assert.Null(risk.Temperature);
        Assert.Equal((decimal)expected, ObservedRisk.Aggregate([(TimeSpan.FromHours(1), risk.OverallLevel)]).Index);
    }

    [Theory]
    [InlineData(-5, RiskLevel.Critical)]
    [InlineData(30, RiskLevel.High)]
    [InlineData(20, RiskLevel.Low)]
    public void ThermalWithoutRoad(decimal temp, RiskLevel expected)
    {
        var input = new SegmentRiskInput(new(0, 0, 5000, temp), null, new(VehicleBodyType.Closed, false),
            new(SensitivityLevel.Low, SensitivityLevel.Medium, SensitivityLevel.Low, 30, 0));
        Assert.Equal(expected, SegmentRiskCalculator.Calculate(input).OverallLevel);
        var common = SegmentRiskCalculator.Calculate(input with { Weather = new(3, 0, 5000, 20) },
            [RoadType.Mountain, RoadType.SingleCarriageway]);
        Assert.Equal(RiskLevel.High, common.Precipitation!.Level);
    }
}
