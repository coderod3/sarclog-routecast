using RouteCast.Api.Pavement;
using RouteCast.Api.Analysis;
using RouteCast.Api.Routing;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class ProviderTests
{
    [Theory]
    [InlineData("0.5", "Y", "Y", true)]
    [InlineData("0.5", "N", "N", false)]
    [InlineData("0.6", "Y", "Y", null)]
    [InlineData("0.5", "Y", "N", null)]
    [InlineData("0.5", "?", "Y", null)]
    public async Task RequireDirectedContinuousPavement(string start, string a, string b, bool? expected)
    {
        const string reference = "here:cm:segment:123#+0..1";
        string Row(string offset, string paved) => System.Text.Json.JsonSerializer.Serialize(new
        {
            segmentRef = "here:cm:segment:123#" + offset,
            attributes = new { LINK_ATTRIBUTE_FCN = new[] { new { PAVED = paved } } }
        });
        var json = "{\"segments\":[" + Row("+0..0.5", a) + "," + Row("+" + start + "..1", b) +
            "," + Row("-0..1", "N") + "]}";
        using var http = new HttpClient(new WeatherHandler((req, _) =>
        {
            Assert.Contains("here:cm:segment:123#+0..1", Uri.UnescapeDataString(req.RequestUri!.Query));
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }));
        var result = await new HereMapAttributes(http, "dummy").GetAsync([reference], default);
        Assert.Equal(expected, result.Values.TryGetValue(reference, out var paved) ? paved : (bool?)null);
    }

    [Fact]
    public async Task AdapterKeepsBothAlternatives()
    {
        const string route = """{"sections":[{"polyline":"BBAAAKAK","summary":{"length":1200,"duration":320}}]}""";
        using var http = new HttpClient(new WeatherHandler((req, _) =>
        {
            Assert.Contains("alternatives=2", req.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent("{\"routes\":[" + string.Join(',', Enumerable.Repeat(route, 3)) + "]}")
            });
        }))
        { BaseAddress = new("https://here.invalid/") };
        var source = new HereRoutes(new TruckRouteClient(http, "fixture"), new TestClock(DateTimeOffset.UnixEpoch));
        var routes = await source.RoutesAsync(new(new(0, 0), new(0, 1), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            DateTimeOffset.UnixEpoch), default);
        Assert.Equal(3, routes.Length);
    }

    [Fact]
    public async Task TravelDurationAndPlannedDeparture()
    {
        var json = """
            {"routes":[{"sections":[{"polyline":"BBAAAKAK",
             "summary":{"length":1200,"duration":320},"travelSummary":{"length":1200,"duration":300}}]}]}
            """;
        using var http = new HttpClient(new WeatherHandler((req, _) =>
        {
            Assert.Contains("departureTime=1970-01-01T00:00:00", Uri.UnescapeDataString(req.RequestUri!.Query));
            Assert.Contains("travelSummary", req.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }))
        { BaseAddress = new("https://here.invalid/") };
        var routes = await new TruckRouteClient(http, "dummy").CalculateAsync(new(new(0, 0, null),
            new(0, 1, null), new(350, 240, 900, 14000, 9500), 2, DateTimeOffset.UnixEpoch), default);
        Assert.Equal(TimeSpan.FromSeconds(300), routes.Primary.Duration);
    }

    [Fact]
    public void MountainOverlapTieAndPavementGaps()
    {
        var part = RouteSegmenter.Split([new([new(0, 0, 0), new(0, .02, 200), new(0, .04, 400)],
            4500, TimeSpan.FromMinutes(5), [new(0, null, "a", ["dividedRoad"], 2250),
                new(1, null, "b", [], 2250)])]).Segments[0];
        var pavement = new Dictionary<string, bool> { ["a"] = true, ["b"] = true };
        var mountain = RoadClassification.Resolve(part, pavement);
        Assert.True(mountain.NetSlope);
        Assert.Equal(RoadType.Mountain, mountain.Type);
        var flat = part with { Geometry = [new(0, 0, 0), new(0, .04, 0)] };
        Assert.Equal("Tie", RoadClassification.Resolve(flat, pavement).Reason);
        pavement.Remove("b");
        Assert.Equal(2250, RoadClassification.Resolve(flat, pavement).UnknownMeters);
        pavement["a"] = false;
        Assert.Equal("InsufficientCoverage", RoadClassification.Resolve(flat, pavement).Reason);
    }

    [Theory]
    [InlineData(RoadType.Divided, "rightDrivingSide", "motorway", "controlledAccessHighway")]
    [InlineData(RoadType.Divided, "rightDrivingSide", "dividedRoad")]
    [InlineData(RoadType.SingleCarriageway, "rightDrivingSide")]
    public void MotorwayIsDividedRoad(RoadType expected, params string[] attributes)
    {
        var part = RouteSegmenter.Split([new([new(0, 0, 0), new(0, .04, 0)], 4500, TimeSpan.FromMinutes(5),
            [new(0, null, "a", [.. attributes], 4500)])]).Segments[0];
        Assert.Equal(expected, RoadClassification.Resolve(part, new Dictionary<string, bool> { ["a"] = true }).Type);
    }

    private sealed class Hanging : IHourlyProvider
    {
        public string Name => "Waiting";
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task ShutdownCancelsSharedIo()
    {
        var provider = new Hanging();
        using var cache = new ForecastCache(provider, TimeProvider.System);
        var key = new ForecastKey(new(1, 2, .05m), DateTimeOffset.UnixEpoch);
        var task = cache.ReadAsync([key]);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cache.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
