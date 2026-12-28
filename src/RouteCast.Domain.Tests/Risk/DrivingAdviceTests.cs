using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Risk;

public class DrivingAdviceTests
{
    private static SegmentRiskResult Risk(RiskLevel rain = RiskLevel.Low, RiskLevel wind = RiskLevel.Low, RiskLevel visibility = RiskLevel.Low,
        RiskLevel temperature = RiskLevel.Low, RiskLevel warning = RiskLevel.Low, RiskLevel road = RiskLevel.Low) =>
        new(new(rain), new(wind), new(visibility), new(temperature), warning, road, RiskLevel.Low,
            new[] { rain, wind, visibility, temperature, warning, road }.Max(), false, false, false);

    [Fact]
    public void ConditionStartsWithTheWorstFactor()
    {
        var weather = new WeatherConditions(12.5m, 40, 300, 25, 72.4m);
        Assert.Equal("Visibilidade de 300 m, chuva de 12,5 mm/h", DrivingAdvice.Condition(Risk(RiskLevel.Moderate, visibility: RiskLevel.High), weather));
        Assert.Equal("Rajada de 72 km/h", DrivingAdvice.Condition(Risk(wind: RiskLevel.High), weather));
        Assert.Equal("Tempo sem restrição", DrivingAdvice.Condition(Risk(), weather));
        Assert.Equal("Sem previsão para a passagem", DrivingAdvice.Condition(null, weather));
    }

    [Fact]
    public void AdviceFollowsLevelAndFactor()
    {
        Assert.Null(DrivingAdvice.Recommend(RiskLevel.Low, Risk()));
        Assert.Contains("mantenha distância", DrivingAdvice.Recommend(RiskLevel.Moderate, Risk(RiskLevel.Moderate)));
        Assert.Contains("não ultrapasse", DrivingAdvice.Recommend(RiskLevel.High, Risk(wind: RiskLevel.High)));
        Assert.Contains("farol baixo", DrivingAdvice.Recommend(RiskLevel.High, Risk(visibility: RiskLevel.High)));
        Assert.Contains("gestor", DrivingAdvice.Recommend(RiskLevel.High, Risk(temperature: RiskLevel.High)));
        Assert.Contains("tempo fechar", DrivingAdvice.Recommend(RiskLevel.High, Risk(warning: RiskLevel.High)));
        Assert.Contains("amarração", DrivingAdvice.Recommend(RiskLevel.High, Risk(road: RiskLevel.High)));
        Assert.StartsWith("Pare em local seguro", DrivingAdvice.Recommend(RiskLevel.Critical, Risk(RiskLevel.Critical)));
        Assert.Contains("Redobre a atenção", DrivingAdvice.Recommend(null, null));
    }
}
