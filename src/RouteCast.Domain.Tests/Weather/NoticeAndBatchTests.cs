using RouteCast.Demo;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Weather;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Weather;

public class NoticeAndBatchTests
{
    [Fact]
    public void OfficialCapColorAndPassage()
    {
        var at = DateTimeOffset.Parse("2026-12-22T12:00:00-03:00");
        var xml = System.Xml.Linq.XElement.Parse("""
            <alert xmlns="urn:oasis:names:tc:emergency:cap:1.2"><identifier>fixture</identifier><sender>INMET</sender>
            <sent>2026-12-20T11:42:13-03:00</sent><status>Actual</status><msgType>Alert</msgType><scope>Public</scope>
            <info><language>pt-BR</language><headline>Aviso de Tempestade. Severidade Grau: Moderate</headline>
            <onset>2026-12-22T00:01:00-03:00</onset><expires>2026-12-22T23:59:00-03:00</expires>
            <parameter><valueName>ColorRisk</valueName><value>#FFFE00</value></parameter>
            <area><polygon>-30.130509,-56.718206 -30.056585,-56.986719 -30.067149,-57.120976 -30.236017,-57.267437 -30.278189,-57.523745 -30.204376,-57.596975 -30.024887,-57.340668 -29.866243,-57.267437 -29.813306,-57.096565 -29.48447,-56.791438 -29.175879,-56.486309 -28.909106,-56.315438 -28.630932,-55.973694 -28.437916,-55.815028 -28.448649,-55.656361 -28.2768,-55.631951 -28.2768,-54.008669 -28.20153,-52.287747 -28.190773,-51.152671 -28.233796,-49.968773 -28.298297,-49.10221 -28.502294,-48.711645 -28.823593,-48.967953 -29.4207,-49.70026 -30.183277,-50.139645 -31.260077,-50.814652 -31.821808,-51.522549 -32.328589,-52.145011 -33.272457,-52.669831 -33.689851,-53.194651 -33.730464,-53.365523 -33.527205,-53.463164 -33.262251,-53.475369 -33.068122,-53.365523 -32.883814,-53.09701 -32.678577,-53.04819 -32.606632,-53.158036 -32.369835,-53.536395 -32.028997,-53.682856 -31.93582,-53.902549 -31.801064,-54.09783 -31.614154,-54.390754 -31.395617,-54.59824 -31.218333,-55.14747 -30.925609,-55.415983 -30.768423,-55.586855 -31.030257,-55.989625 -30.799881,-55.965214 -30.130509,-56.718206</polygon></area></info></alert>
            """);
        var snapshot = Inmet.Parse([xml], at);
        var notice = Assert.Single(snapshot.Notices);
        var point = notice.Areas[0][0];
        var end = notice.Areas[0][1];
        var hour = TimeSpan.FromHours(1);
        var grid = new RouteSampling([new DrivingSegment(0, [point, end], 1000, hour, TimingSource.Summary, [], 1000, DistanceSource.Local, false)], dense: false);
        var sample = new WeatherSample(0, default, at, at, hour, point);
        Assert.Equal(OfficialWeatherWarning.Yellow, snapshot.Match(sample, TimeSpan.Zero, grid)?.Color);
        Assert.Null(snapshot.Match(sample with { StartUtc = notice.Until }, TimeSpan.Zero, grid));
    }

    [Fact]
    public async Task AnInvalidRowDoesNotBlockFollowingBatchesOrAnotherTrip()
    {
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        var n = 0;
        var handler = new WeatherHandler(async (request, ct) =>
        {
            var response = CoverageTests.Multi(request);
            if (++n != 1) return response;
            var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
            json["locations"]![0]!["days"] = null;
            response.Content = JsonContent.Create(json);
            return response;
        });
        using var client = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(client, "fixture", clock, 20), clock);
        var keys = Enumerable.Range(0, 42).Select(i => new ForecastKey(new(0, i, .05m), clock.Now)).ToArray();
        var result = await cache.ReadAsync(keys.Take(41));
        Assert.Equal(3, handler.Calls);
        Assert.Equal(40, result.Values.Count(x => x.Status == ForecastStatus.Fresh));
        Assert.Single(result.Values, x => x.Error == ForecastError.InvalidPayload);
        Assert.Equal(ForecastStatus.Fresh, (await cache.ReadAsync([keys[41]]))[keys[41]].Status);
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task LastLocationLoadsWhenBudgetReturns()
    {
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        var handler = new WeatherHandler((req, _) => Task.FromResult(CoverageTests.Multi(req)));
        using var http = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(http, "fixture", clock, 20), clock, capacity: 360000);
        var keys = Enumerable.Range(0, 565).Select(i => new ForecastKey(new(0, i * .05m, .05m), clock.Now)).ToArray();
        var limited = await cache.ReadAsync(keys, maxCalls: 564);
        Assert.Single(limited.Values, x => x.Error == ForecastError.Budget);
        Assert.Equal(564, limited.Values.Count(x => x.Status == ForecastStatus.Fresh));
        var complete = await cache.ReadAsync(keys, maxCalls: 1);
        Assert.All(complete.Values, x => Assert.Equal(ForecastStatus.Fresh, x.Status));
        Assert.Equal(565, cache.QueryCost);
    }

    [Fact]
    public async Task ProgressivePagesReuseGeometryAndFinishEveryWindow()
    {
        var now = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
        var clock = new TestClock(now);
        var handler = new WeatherHandler((request, _) => Task.FromResult(CoverageTests.Multi(request, now)));
        using var client = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(client, "fixture", clock, 20), clock, capacity: 360000);
        var engine = Fixtures.Analysis(new CoverageTests.Roads(new SyntheticSource(clock)), null, cache, 40);
        var input = new AnalysisInput(new(0, 0), new(0, 3000000 / 6371008.8 * 180 / Math.PI),
            new(350, 240, 900, 14000, 9500), new(VehicleBodyType.Closed, false),
            new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low), now.AddDays(7), true);
        var report = await engine.AnalyzeAsync(input, now, default);
        Assert.Equal(40, report.Progress!.Loaded);
        Assert.True(report.Progress.Pending > 0);
        Assert.Equal(2, handler.Calls);
        for (var step = 0; step < 20 && report.Progress!.Pending > 0; step++)
        {
            var previous = report.Progress.Loaded;
            report = await engine.AnalyzeAsync(input, now, default, report.Saved());
            Assert.Equal(0, report.Diagnostics.RoutingHttp);
            Assert.True(report.Progress!.Loaded > previous);
        }
        Assert.Equal(report.Progress!.Total, report.Progress.Loaded);
        Assert.Equal((long)report.Progress.Total, cache.QueryCost);
        Assert.All(report.Routes, route => Assert.All(route.Candidates, c =>
        {
            Assert.True(c.WeatherComplete && c.Comparable);
            Assert.Equal(49m, c.Risk.Index);
            Assert.NotEmpty(c.Stops);
        }));
    }
}
