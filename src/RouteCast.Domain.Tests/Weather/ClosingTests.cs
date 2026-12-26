using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using RouteCast.Demo;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using Xunit;

namespace RouteCast.Domain.Tests.Weather;

public class ClosingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(8);
    private static readonly ForecastKey Key = new(new(0, 0, .05m), Now);

    [Theory]
    [InlineData(200)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task AlternatePreservesPrimaryAndAlignsIntervals(int status)
    {
        var clock = new TestClock(Now);
        var handler = new WeatherHandler((req, ct) =>
        {
            Assert.Equal("api.open-meteo.com", req.RequestUri!.Host);
            Assert.DoesNotContain("key=", req.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = JsonContent.Create(new
                {
                    utc_offset_seconds = 0,
                    hourly = new
                    {
                        time = new[] { Now.ToUnixTimeSeconds(), Now.AddHours(1).ToUnixTimeSeconds() },
                        precipitation = new[] { 5, 9 },
                        wind_speed_10m = new[] { 12, 13 },
                        wind_gusts_10m = new[] { 15, 30 },
                        visibility = new[] { 8000, 7000 },
                        temperature_2m = new[] { 24, 25 }
                    }
                })
            });
        });
        using var http = new HttpClient(handler);
        using var main = new ForecastCache(new WindOnly(), clock);
        using var other = new ForecastCache(new OpenMeteo(http, clock), clock);
        var collector = new ForecastCollector(main, other);
        var row = (await collector.ReadAsync([Key], 10, new(), default)).Forecasts[Key];
        var calls = handler.Calls;
        var h = row.Hour!;
        Assert.Equal(1, h.WindKph);
        Assert.Equal(Now.AddMinutes(-2), h.RetrievedUtc);
        if (status != 200)
        {
            Assert.Null(h.GustKph);
            Assert.False(h.EssentialComplete);
            Assert.Equal(status == 429 ? "RateLimited" : "Transport", row.AlternateIssue);
            return;
        }
        await collector.ReadAsync([Key], 10, new(), default);
        Assert.Equal((1, 1), (calls, handler.Calls));
        Assert.Equal(9, h.PrecipitationMmPerHour);
        Assert.Equal(30, h.GustKph);
        Assert.Equal(8000, h.VisibilityMeters);
        Assert.Equal(24, h.TemperatureCelsius);
        Assert.Equal("Visual Crossing", h.FieldSources!["wind"]);
        Assert.Equal(Now, h.FieldRetrievedUtc!["gust"]);
    }

    [Fact]
    public async Task MainProviderUsesTheTimeLeftWhenTheAlternateRefuses()
    {
        using var http = new HttpClient(new WeatherHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))));
        var clock = new TestClock(Now);
        using var main = new ForecastCache(new Slow(), clock, concurrency: 1);
        using var other = new ForecastCache(new OpenMeteo(http, clock), clock);
        var keys = Enumerable.Range(0, 6).Select(i => new ForecastKey(new(i, 0, 1), Now)).ToArray();
        var data = await new ForecastCollector(main, other).ReadAsync(keys, 100, new(), default, TimeSpan.FromMilliseconds(700));
        Assert.All(data.Forecasts.Values, f => Assert.Equal(ForecastStatus.Fresh, f.Status));
    }

    private sealed class Slow : IHourlyProvider
    {
        public string Name => "Visual Crossing";
        public async Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            await Task.Delay(200, ct);
            return new(new Dictionary<DateTimeOffset, ForecastHour> { [Now] = new(Now, Now, Name, "UTC", 0, 1, 2, 9000, 20) });
        }
    }

    private sealed class WindOnly : IHourlyProvider
    {
        public string Name => "Visual Crossing";
        public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct) => Task.FromResult(new ForecastWindow(
            new Dictionary<DateTimeOffset, ForecastHour> { [Now] = new(Now, Now.AddMinutes(-2), Name, "UTC", null, 1, null, null, null) }));
    }

    private sealed class ManySections : IRouteSource
    {
        public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            var sections = Enumerable.Range(0, 2600).Select(i =>
            {
                Position a = new(0, i * .00001), b = new(0, (i + 1) * .00001);
                return new RouteSection([a, b], RouteSegmenter.Distance(a, b), TimeSpan.FromSeconds(20), []);
            }).ToArray();
            var route = new Itinerary(sections, false, []);
            return Task.FromResult<Itinerary[]>([route, route, route]);
        }
    }

    [Fact]
    public async Task MoreThanFiftyThousandSamplesKeepEveryDrivingTick()
    {
        var source = new SyntheticSource(new TestClock(Now));
        using var cache = new ForecastCache(source, new TestClock(Now));
        var service = Fixtures.Analysis(new ManySections(), null, cache, 40, 90);
        var input = new AnalysisInput(new(0, 0), new(0, .026), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            Now.AddDays(5), WithStops: true, WindowHours: 6);
        var result = await service.AnalyzeAsync(input, Now, default);
        Assert.True(result.Diagnostics.Samples > 50000);
        Assert.False(result.Diagnostics.BudgetExhausted);
        Assert.All(result.Routes, r =>
        {
            Assert.Equal(7, r.Candidates.Length);
            Assert.All(r.Candidates, c =>
            {
                Assert.All(c.FreshTicks.Values, t => Assert.Equal(r.Driving.Ticks, t));
                Assert.All(c.Segments, s => Assert.Equal(s.Driving.Ticks, s.Samples.Sum(x => x.DrivingDuration.Ticks)));
            });
        });
    }

    private sealed class LongCorridor : IRouteSource, IHourlyProvider
    {
        public string Name => "Fixture";
        public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            var sections = Enumerable.Range(0, 1605).Select(i =>
            {
                Position a = new(0, i * .05), b = new(0, (i + 1) * .05);
                return new RouteSection([a, b], RouteSegmenter.Distance(a, b), TimeSpan.FromSeconds(30), []);
            }).ToArray();
            return Task.FromResult<Itinerary[]>([new(sections, false, [])]);
        }
        public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            var hours = Enumerable.Range(0, 48).Select(i => Now.AddDays(1).AddHours(i)).ToDictionary(t => t,
                t => new ForecastHour(t, Now, Name, "UTC", 0, 4, 6, 8000, 22));
            return Task.FromResult(new ForecastWindow(hours, Now.AddDays(3)));
        }
    }

    [Fact]
    public async Task EveryCellBeyondTheOld1600LimitIsReturned()
    {
        var source = new LongCorridor();
        using var cache = new ForecastCache(source, new TestClock(Now));
        var service = Fixtures.Analysis(source, null, cache, 2000);
        var input = new AnalysisInput(new(0, 0), new(0, 80.25), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            Now.AddDays(1), WindowHours: 0);
        var result = await service.AnalyzeAsync(input, Now, default);
        Assert.True(result.Diagnostics.Cells > 1600);
        Assert.Equal(result.Diagnostics.Cells, result.Diagnostics.ForecastCalls);
        Assert.All(result.Routes[0].Candidates, c => Assert.True(c.WeatherComplete));
    }

    [Fact]
    public async Task TwoStopoversStayOrderedAndOnlyTheWrongAlternativeIsBlocked()
    {
        var via = new Position[] { new(1, 2), new(3, 4) };
        var handler = new WeatherHandler((request, ct) =>
        {
            Assert.Contains("&via=1,2&via=3,4", Uri.UnescapeDataString(request.RequestUri!.Query));
            object Section(Position end) => new
            {
                polyline = "B1B_gqgDvwpkJw-B_rtD_5kEA_siC_5kEA",
                summary = new { length = 1500, duration = 400 },
                arrival = new { place = new { originalLocation = new { lat = end.Latitude, lng = end.Longitude } } }
            };
            return Task.FromResult(new HttpResponseMessage
            {
                Content = JsonContent.Create(new
                {
                    routes = new[]{
                new {sections=new[]{Section(via[0]),Section(via[1]),Section(new(5,6))}},
                new {sections=new[]{Section(via[1]),Section(via[0]),Section(new(5,6))}} }
                })
            });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://router.hereapi.com/") };
        var source = new HereRoutes(new RouteCast.Api.Routing.TruckRouteClient(http, "test"), new TestClock(Now));
        var input = new AnalysisInput(new(0, 0), new(5, 6), new(350, 240, 900, 14000, 9500), new(VehicleBodyType.Closed, false),
            new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low), Now.AddDays(2), Via: via);
        var routes = await source.RoutesAsync(input, default);
        Assert.False(routes[0].Blocked);
        Assert.True(routes[1].Blocked);
        Assert.Equal(3, routes[0].Sections.Length);
    }

    [Fact]
    public async Task IncompleteRssKeepsValidCapAndReadsNextWisPageOncePerEtag()
    {
        const string cap = """
            <alert xmlns="urn:oasis:names:tc:emergency:cap:1.2"><identifier>one</identifier><sender>publisher</sender>
            <sent>1970-01-09T00:00:00Z</sent><status>Actual</status><msgType>Alert</msgType><scope>Public</scope>
            <info><expires>1970-01-10T23:00:00Z</expires><headline>Amarelo</headline>
            <area><polygon>0,0 0,1 1,1 0,0</polygon></area></info></alert>
            """;
        const string prefix = "data/br-inmet/data/core/weather/advisories-warnings/";
        var clock = new TestClock(Now);
        int objects = 0, pages = 0;
        var handler = new WeatherHandler((req, ct) =>
        {
            var u = req.RequestUri!;
            string payload;
            if (u.Host.StartsWith("wis2") && u.Query.Length > 0)
            {
                Interlocked.Increment(ref pages);
                var first = !u.Query.Contains("continuation-token");
                var item = $"<Contents><Key>{prefix}INMET-ALERT-12_19700109.xml</Key><ETag>one</ETag></Contents>";
                payload = "<ListBucketResult xmlns='http://s3.amazonaws.com/doc/2006-03-01/'>" + item +
                    (first ? "<IsTruncated>true</IsTruncated><NextContinuationToken>p2</NextContinuationToken>" :
                    "<IsTruncated>false</IsTruncated>" + item.Replace("12_", "13_").Replace("one", "two")) + "</ListBucketResult>";
            }
            else if (u.Host.StartsWith("wis2")) { Interlocked.Increment(ref objects); payload = cap.Replace("one", u.AbsolutePath.Contains("13_") ? "three" : "two"); }
            else if (u.AbsolutePath == "/avisos/rss") payload = "<rss><channel><title>INMET</title><item><link>https://apiprevmet3.inmet.gov.br/avisos/rss/1</link></item><item><link>https://apiprevmet3.inmet.gov.br/avisos/rss/2</link></item></channel></rss>";
            else if (u.AbsolutePath.EndsWith("/1")) payload = cap;
            else return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(payload) });
        });
        using var http = new HttpClient(handler);
        var reader = new Inmet(http, clock, true);
        for (int i = 0; i < 2; i++)
        {
            var snapshot = await reader.ReadAsync(default);
            Assert.False(snapshot.Complete);
            Assert.Equal(3, snapshot.Notices.Length);
            Assert.True(snapshot.MissingDocuments >= 1);
            Assert.Equal(2, snapshot.Notices.Count(n => n.Source.Contains("WIS2")));
            clock.Now = clock.Now.AddMinutes(6);
        }
        Assert.Equal(4, pages);
        Assert.Equal(2, objects);
    }
}
