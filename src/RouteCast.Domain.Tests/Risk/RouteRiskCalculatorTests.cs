using Xunit;
using RouteCast.Domain.Risk;
using static RouteCast.Domain.Risk.RiskLevel;
using static RouteCast.Domain.Risk.RouteRiskCalculator;

namespace RouteCast.Domain.Tests.Risk;

public class RouteRiskCalculatorTests
{
    private static SegmentRiskExposure Drive(RiskLevel level, int minutes) =>
        new(level, TimeSpan.FromMinutes(minutes));

    [Theory]
    [InlineData(Low, 0, 10, "0")]
    [InlineData(Moderate, 5, 10, "37")]
    [InlineData(Moderate, 10, 10, "49")]
    [InlineData(High, 1, 10, "52.4")]
    [InlineData(High, 175, 335, "62.537313432835820895522388060")]
    [InlineData(Critical, 1, 600, "75.04")]
    [InlineData(Critical, 10, 10, "99")]
    public void OfficialIndex(RiskLevel level, int exposed, int total, string expected)
    {
        List<SegmentRiskExposure> segments = [];
        if (exposed > 0) segments.Add(Drive(level, exposed));
        if (total > exposed) segments.Add(Drive(Low, total - exposed));
        var result = Calculate(segments);
        Assert.Equal(level, result.MaximumLevel);
        Assert.Equal(level, result.OverallLevel);
        Assert.Equal(TimeSpan.FromMinutes(total), result.TotalDrivingDuration);
        Assert.Equal(TimeSpan.FromMinutes(exposed), result.ExposedDrivingDuration);
        Assert.Equal((decimal)exposed / total, result.ExposureFraction);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.RiskIndex);
    }

    [Fact]
    public void OrderAndSplittingDoNotChangeMixedExposure()
    {
        var result = Calculate([Drive(High, 2), Drive(Low, 5), Drive(Moderate, 3)]);
        Assert.Equal(62m, result.RiskIndex);
        Assert.Equal(result, Calculate([Drive(Moderate, 3), Drive(High, 1), Drive(High, 1), Drive(Low, 5)]));
    }

    [Fact]
    public void OnlyDrivingTimeCounts()
    {
        var stop = TimeSpan.FromMinutes(60);
        var elapsed = TimeSpan.FromMinutes(70);
        var result = Calculate([new(Moderate, elapsed - stop), Drive(Low, 10)]);
        Assert.Equal(TimeSpan.FromMinutes(20), result.TotalDrivingDuration);
        Assert.Equal(37m, result.RiskIndex);
    }

    [Fact]
    public void RejectInvalidRoutes()
    {
        Assert.Throws<ArgumentException>(() => Calculate([]));
        Assert.Throws<ArgumentNullException>(() => Calculate(null!));
        Assert.Throws<ArgumentNullException>(() => Calculate([null!]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Calculate([Drive((RiskLevel)4, 1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Calculate([Drive(Low, 0)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Calculate([Drive(High, -1)]));
    }
}
