using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using RouteCast.Demo;
using RouteCast.Api.Providers;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Weather;

public class CoverageTests(ITestOutputHelper log)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private readonly TestClock clock = new(Now);

    internal sealed class Roads(SyntheticSource source) : IRouteSource
    {
        public async Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            var routes = await source.RoutesAsync(input, ct);
            foreach (var route in routes)
                if (route.Sections[0].ProviderMeters >= 3999998)
                    route.Sections[0] = route.Sections[0] with { ProviderMeters = 4000000, Spans = [route.Sections[0].Spans[0] with { LengthMeters = 4000000 }] };
            return routes.WithoutRoadDetails().Select(r => r with { Blocked = false, Notices = [] }).ToArray();
        }
    }

    internal static HttpResponseMessage Multi(HttpRequestMessage req, DateTimeOffset start = default, bool withVisibility = true)
    {
        var uri = req.RequestUri!;
        var points = uri.AbsolutePath.Contains("timelinemulti")
            ? Uri.UnescapeDataString(uri.Query.Split("locations=")[1].Split('&')[0]).Split('|')
            : [uri.Segments.Last()];
        if (start == default) start = Now;
        var days = Enumerable.Range(0, 15).Select(d => new
        {
            datetime = start.AddDays(d).ToString("yyyy-MM-dd"),
            hours = Enumerable.Range(0, 24).Select(h => new
            {
                datetime = $"{h:D2}:00:00",
                datetimeEpoch = start.ToUnixTimeSeconds() + (d * 24 + h) * 3600,
                source = "fcst",
                precip = 2.5m,
                temp = 18,
                windspeed = 5,
                windgust = 8,
                visibility = withVisibility ? (int?)10 : null
            }).ToArray()
        }).ToArray();
        var rows = points.Reverse().Select(x => new
        {
            latitude = decimal.Parse(x.Split(',')[0], CultureInfo.InvariantCulture),
            longitude = decimal.Parse(x.Split(',')[1], CultureInfo.InvariantCulture),
            timezone = "UTC",
            days,
            queryCost = 1
        }).ToArray();
        return new()
        {
            Content = points.Length == 1 ? JsonContent.Create(rows[0]) :
            JsonContent.Create(new { locations = rows, queryCost = rows.Length })
        };
    }

    [Theory]
    [InlineData(0, false, 1)]
    [InlineData(0, true, 1)]
    [InlineData(3, false, 7)]
    [InlineData(3, true, 4)]
    [InlineData(6, false, 13)]
    [InlineData(6, true, 7)]
    public async Task FullCoverage(int hours, bool stops, int count)
    {
        double meters = hours == 6 ? 3999999 : 250000;
        var fixture = new SyntheticSource(clock);
        var handler = new WeatherHandler((req, _) => Task.FromResult(Multi(req)));
        using var client = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(client, "dummy", clock, 20), clock, capacity: 360000);
        var service = Fixtures.Analysis(new Roads(fixture), null, cache, 700);
        var input = new AnalysisInput(new(0, 0), new(0, meters / 6371008.8 * 180 / Math.PI), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            Now.AddDays(8), stops, WindowHours: hours);
        var report = await service.AnalyzeAsync(input, Now, default);
        Assert.Equal(3, report.Routes.Length);
        Assert.Equal(3, report.Best.Length);
        foreach (var route in report.Routes)
        {
            if (hours == 6) Assert.Equal(4000000, route.Source!.Sections[0].ProviderMeters);
            Assert.Equal(count, route.Candidates.Length);
            Assert.Equal(TimeSpan.Zero, Assert.Single(route.BestTimes).Shift);
            Assert.All(route.Candidates, c =>
            {
                Assert.Equal(49m, c.Risk.Index);
                Assert.True(c.Comparable && c.WeatherComplete);
                Assert.All(c.FreshTicks.Values, v => Assert.Equal(route.Driving.Ticks, v));
                if (stops && hours == 6) Assert.NotEmpty(c.Stops);
            });
        }
        Assert.Equal(report.Diagnostics.Cells, cache.QueryCost);
        var repeat = await service.AnalyzeAsync(input, Now, default);
        Assert.Equal(0, repeat.Diagnostics.ForecastHttp);
        Assert.Equal(report.Best, repeat.Best);
        log.WriteLine($"hours={hours} stops={stops} cells={report.Diagnostics.Cells} http={handler.Calls} ms={report.Diagnostics.Milliseconds}");
        var point = await service.AnalyzeAsync(input with { WindowHours = 0 }, Now, default, [report.Routes[0].Source!]);
        Assert.Single(point.Routes[0].Candidates);
        await Assert.ThrowsAsync<ArgumentException>(() => service.AnalyzeAsync(input with { WindowHours = 7 }, Now, default));
    }

    [Fact]
    public async Task DuplicateMissingAndFinalSingleton()
    {
        var handler = new WeatherHandler((req, _) =>
        {
            if (!req.RequestUri!.AbsolutePath.EndsWith("timelinemulti")) return Task.FromResult(Multi(req));
            var row = JsonSerializer.Deserialize<Dictionary<string, object>>(TimelineTests.Payload("UTC", Now))!;
            row["latitude"] = 0; row["longitude"] = 0;
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(new { locations = new[] { row, row } }) });
        });
        using var http = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(http, "dummy", clock, 20), clock);
        var keys = Enumerable.Range(0, 2).Select(i => new ForecastKey(new(0, i, .05m), Now)).ToArray();
        Assert.All((await cache.ReadAsync(keys)).Values, f => Assert.Equal(ForecastError.InvalidPayload, f.Error));
        clock.Now = Now.AddMinutes(2);
        Assert.Equal(ForecastStatus.Fresh, (await cache.ReadAsync(keys.Take(1)))[keys[0]].Status);
    }

    [Fact]
    public async Task ShortThrottleReservesBothAttempts()
    {
        int calls = 0;
        var quota = new CountingQuota();
        var handler = new WeatherHandler((req, _) =>
        {
            if (++calls > 1) return Task.FromResult(Multi(req, new DateTimeOffset(DateTime.UtcNow.Date)));
            var throttle = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            throttle.Headers.RetryAfter = new(TimeSpan.FromSeconds(1));
            return Task.FromResult(throttle);
        });
        using var http = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(http, "fixture", TimeProvider.System, 20, quota), TimeProvider.System);
        var keys = Enumerable.Range(0, 2).Select(i => new ForecastKey(new(0, i, .05m), new DateTimeOffset(DateTime.UtcNow.Date))).ToArray();
        var result = await cache.ReadAsync(keys);
        Assert.All(result.Values, r => Assert.Equal(ForecastStatus.Fresh, r.Status));
        Assert.Equal(2, calls);
        Assert.Equal((4, 2), (quota.Reserved, quota.Confirmed));
        Assert.Equal(2, cache.QueryCost);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(408)]
    [InlineData(200)]
    public async Task InvalidGeminiFallback(int status)
    {
        using var http = new HttpClient(new WeatherHandler((_, _) => status == 408 ? throw new TaskCanceledException() :
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("bad") })));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { { "GEMINI_API_KEY", "fixture" } }).Build();
        Assert.Null(await new TravelSummary(http, config).Generate(["Fato"], ["Dica"], default));
    }

    [Fact]
    public async Task KeepActiveNoticeOnFailure()
    {
        const string url = "https://apiprevmet3.inmet.gov.br/avisos/rss";
        var cap = """<alert xmlns="urn:oasis:names:tc:emergency:cap:1.2"><identifier>1</identifier><sender>test</sender><sent>1970-01-01T00:00:00Z</sent><status>Actual</status><scope>Public</scope><msgType>Alert</msgType><info><headline>Grau: Perigo</headline><expires>1970-01-01T01:00:00Z</expires><area><polygon>0,0 1,1 0,1 0,0</polygon></area></info></alert>""";
        var feed = $"<rss><channel><title>INMET</title><lastBuildDate>{Now:R}</lastBuildDate><item><link>{url}/1</link></item></channel></rss>";
        var handler = new WeatherHandler((req, _) => Task.FromResult(new HttpResponseMessage { Content = new StringContent(req.RequestUri!.AbsoluteUri == url ? feed : cap) }));
        using var http = new HttpClient(handler);
        var inmet = new Inmet(http, clock);
        var first = await inmet.ReadAsync(default);
        Assert.True(first.Complete);
        Assert.Same(first, await inmet.ReadAsync(default));
        Assert.Equal(2, handler.Calls);
        clock.Now = Now.AddMinutes(6);
        cap = cap.Replace("Alert", "Update").Replace("<info>", "<references>test,1,1970-01-01T00:00:00Z</references><info>").Replace("Grau: Perigo", "Unknown");
        var broken = await inmet.ReadAsync(default);
        Assert.False(broken.Complete);
        Assert.Equal(Now, Assert.Single(broken.Notices).Retrieved);
        clock.Now = Now.AddMinutes(9);
        feed = "<rss><channel><title>INMET</title></channel></rss>";
        Assert.False((await inmet.ReadAsync(default)).Complete);
        clock.Now = Now.AddHours(2);
        Assert.Empty((await inmet.ReadAsync(default)).Notices);
    }
}
