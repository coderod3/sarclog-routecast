using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Risk;

public class CompletenessTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void PartialEvidenceDoesNotConfirmLowRisk(bool gust, bool warning)
    {
        var weather = new WeatherConditions(0, 0, 3000, 20, gust ? 0 : null,
            warning ? OfficialWeatherWarning.None : null);
        var segment = SegmentRiskCalculator.Calculate(new(weather, RoadType.Divided,
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low)));
        var route = RouteRiskCalculator.Calculate([segment.ForDriving(TimeSpan.FromTicks(1)),
            new(RiskLevel.Low, TimeSpan.FromMinutes(30))]);
        Assert.Equal(gust && warning, route.IsComplete);
        Assert.Equal(gust && warning ? RiskLevel.Low : (RiskLevel?)null, segment.ConfirmedLevel);
        Assert.Equal(segment.ConfirmedLevel, route.ConfirmedLevel);
    }

    [Fact]
    public void LowestTimeResolutionDoesNotRoundAwayCriticalExposure()
    {
        var route = RouteRiskCalculator.Calculate([new(RiskLevel.Critical, TimeSpan.FromTicks(1), false),
            new(RiskLevel.Low, TimeSpan.FromTicks(9999999))]);
        Assert.Equal(75.0000024m, route.RiskIndex);
        Assert.Equal(RiskLevel.Critical, route.MaximumLevel);
        Assert.Null(route.ConfirmedLevel);
    }
}
