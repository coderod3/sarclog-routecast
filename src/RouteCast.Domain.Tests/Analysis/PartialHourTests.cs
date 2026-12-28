using RouteCast.Demo;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class PartialHourTests : IRouteSource
{
    private bool two, described;
    public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
    {
        var hour = TimeSpan.FromHours(1);
        RouteSection Part(double x) => new([new(0, x, 0), new(0, x + .01, 0)], 1112, hour, [new(0, hour, "a", [], 1112)]);
        Itinerary[] routes = [new(two ? [Part(0), Part(.01)] : [Part(0)], false, [])];
        return Task.FromResult(described ? routes : routes.WithoutRoadDetails());
    }

    [Theory]
    [InlineData(true, 62)]
    [InlineData(false, 99)]
    public async Task MissingIntervalKeepsTotalDuration(bool split, int expected)
    {
        two = split;
        var now = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(now);
        var json = TimelineTests.Payload("UTC", now.AddHours(split ? 2 : 3))
            .Replace("\"precip\":0", split ? "\"precip\":10" : "\"precip\":30");
        using var http = new HttpClient(new WeatherHandler((_, _) => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) })));
        using var forecasts = new ForecastCache(new TimelineProvider(http, "dummy", clock), clock);
        var engine = Fixtures.Analysis(this, null, forecasts);
        var report = await engine.AnalyzeAsync(new(new(0, 0), new(0, .02), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            now.AddMinutes(split ? 120 : 150), WindowHours: 0), now, default);
        var route = Assert.Single(report.Routes);
        var c = Assert.Single(route.Candidates);
        var option = OptionSummary.Describe(report, route, c, 0);
        Assert.Equal(expected, c.Risk.Index);
        Assert.Equal(50, option.WeatherPercent);
        Assert.Empty(report.Best);
        Assert.False(c.ApprovalEvidence);
        if (split) Assert.Null(c.Segments[1].ObservedLevel);
        else
        {
            var segment = Assert.Single(c.Segments);
            Assert.True(segment.PeakIndex > 0);
            Assert.Contains("chuva 30 mm/h", OptionSummary.Explain(segment));
            Assert.Equal(now.AddHours(3), segment.Forecasts[segment.PeakIndex].Hour!.ValidUtc);
        }
    }

    [Theory]
    [InlineData("\"precip\":30,\"windspeed\":0,\"windgust\":0,\"temp\":20", 99, "chuva")]
    [InlineData("\"windspeed\":100,\"visibility\":5", 99, "vento")]
    [InlineData("\"precip\":30,\"visibility\":1e90,\"temp\":null,\"windspeed\":\"x\"", 99, "chuva")]
    [InlineData("\"precip\":30,\"windgust\":-2,\"visibility\":1e27", 99, "chuva")]
    [InlineData("\"precip\":30", 99, "chuva")]
    [InlineData("\"windgust\":100", 99, "vento")]
    [InlineData("\"visibility\":0.1", 99, "visibilidade")]
    [InlineData("\"windspeed\":61", 99, "vento", true)]
    [InlineData("\"temp\":-5", 99, "temperatura", false, true)]
    [InlineData("\"precip\":2.5", 49, "chuva", false, true)]
    [InlineData("\"precip\":2.5", 74, "chuva", false, false, true)]
    [InlineData("\"precip\":0", 0, "baixo")]
    [InlineData("\"temp\":20", null, "")]
    public async Task FromTimeline(string attributes, int? expected, string reason, bool high = false, bool thermal = false, bool paved = false)
    {
        described = paved;
        var now = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(now);
        var json = TimelineTests.Payload("UTC", now.AddHours(2)).Replace("\"temp\":-3,\"precip\":0,\"windspeed\":15,\"windgust\":18,\"visibility\":1.25", attributes);
        using var http = new HttpClient(new WeatherHandler((_, _) => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) })));
        using var forecasts = new ForecastCache(new TimelineProvider(http, "dummy", clock), clock);
        var engine = Fixtures.Analysis(this, paved ? new SyntheticSource(clock) : null, forecasts);
        var report = await engine.AnalyzeAsync(new(new(0, 0), new(0, .01), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, high), new(SensitivityLevel.Low, thermal ? SensitivityLevel.Medium : SensitivityLevel.Low, SensitivityLevel.Low, 30, 0), now.AddHours(2), WindowHours: 0), now, default);
        var route = Assert.Single(report.Routes);
        var c = Assert.Single(route.Candidates);
        var o = OptionSummary.Describe(report, route, c, 0);
        Assert.Equal((decimal?)expected, c.Risk.Index);
        var s = Assert.Single(c.Segments);
        Assert.Equal(now.AddHours(2), s.Forecasts[0].Hour!.ValidUtc);
        Assert.Contains(reason, OptionSummary.Explain(s));
        if (!attributes.Contains("visibility")) Assert.Contains("visibilidade", o.Missing);
        if (!attributes.Contains("precip")) Assert.Contains("chuva", o.Missing);
        if (thermal && !attributes.Contains("temp")) Assert.Contains("temperatura", o.Missing);
        Assert.Equal(expected.HasValue, o.Recommended);
        Assert.False(c.ApprovalEvidence);
    }
}
