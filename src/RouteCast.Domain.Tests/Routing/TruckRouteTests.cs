using System.Net;
using Xunit;
using RouteCast.Api.Routing;
using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Tests.Routing;

public class TruckRouteTests
{
    private static readonly TruckRequest Request = new(new(0, 0, null), new(0, 1.5, null),
        new(400, 250, 1800, 32000, 25000));

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add(request.RequestUri!);
            return send(ct);
        }
    }

    private static HttpClient Http(Handler handler) => new(handler) { BaseAddress = new("https://here.invalid/") };

    private const string Route = """
        {"sections":[
          {"polyline":"BBAAAKAK","summary":{"length":112000,"duration":600},
           "notices":[{"code":"violatedVehicleRestriction","severity":"critical","details":[{"maxHeight":350}]}],
           "spans":[{"offset":0,"duration":400,"segmentRef":"+here:cm:segment:1","notices":[0]},
                    {"offset":1,"duration":200,"streetAttributes":["dirtRoad"]}]},
          {"polyline":"BxBAUUAKU","summary":{"length":56000,"duration":400}}
        ]}
        """;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task TruckToPassages(int count)
    {
        var json = "{\"notices\":[{\"code\":\"example\"}],\"routes\":[" +
            string.Join(",", Enumerable.Repeat(Route, count)) + "]}";
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) }));
        using var http = Http(handler);
        var routes = await new TruckRouteClient(http, "dummy").CalculateAsync(Request, default);
        var uri = Assert.Single(handler.Calls);
        Assert.Equal("/v8/routes", uri.AbsolutePath);
        var query = Uri.UnescapeDataString(uri.Query.TrimStart('?')).Split('&');
        foreach (var parameter in new[] { "transportMode=truck", "alternatives=2", "vehicle[height]=400",
            "vehicle[width]=250", "vehicle[length]=1800", "vehicle[grossWeight]=32000", "vehicle[currentWeight]=25000",
            "origin=0,0", "destination=0,1.5", "return=summary,polyline,elevation,travelSummary",
            "spans=length,duration,streetAttributes,segmentRef,notices" })
            Assert.Contains(parameter, query);
        Assert.DoesNotContain("transportMode=car", query);
        Assert.Equal(count - 1, routes.Alternatives.Length);
        Assert.Single(routes.Notices);
        var route = routes.Primary;
        Assert.True(route.RequiresReview);
        Assert.Empty(routes.UnblockedRoutes);
        Assert.Equal(168000, route.LengthMeters);
        Assert.Equal(TimeSpan.FromSeconds(1000), route.Duration);
        var section = route.Sections[0];
        Assert.Null(section.Geometry[0].ElevationMeters);
        Assert.Null(section.Spans[0].Attributes);
        Assert.Equal(1, section.Spans[1].Offset);
        Assert.Equal(0, section.Spans[0].Details.GetProperty("notices")[0].GetInt32());
        Assert.Equal("critical", section.Notices[0].GetProperty("severity").GetString());
        Assert.Equal(20, route.Sections[1].Geometry[^1].ElevationMeters);
        var limit = Assert.Single(RouteCast.Api.Analysis.HereRoutes.Restrictions(route)!);
        Assert.Equal(["altura até 3,5 m"], limit.Limits);
        Assert.Equal(0, limit.StartMeters);
        Assert.InRange(limit.Meters, 55_000, 56_000);
        Assert.False(limit.TimeDependent);
        Assert.Empty(route.Sections[1].Spans);

        var split = RouteSegmenter.Split(route.Sections.Select(s => new RouteSection(
            [.. s.Geometry.Select(p => new Position(p.Latitude, p.Longitude, p.ElevationMeters))],
            s.LengthMeters, s.Duration,
            [.. s.Spans.Select(a => new RoadSpan(a.Offset, a.Duration, a.SegmentRef, a.Attributes, a.LengthMeters))])));
        Assert.Equal(new[] { 0, 0, 0, 1, 1 }, split.Segments.Select(s => s.SectionIndex));
        Assert.Equal("+here:cm:segment:1", split.Segments[0].Spans[0].SegmentRef);
        Assert.Equal(1.5, split.Segments[^1].Geometry[^1].Longitude);
        Assert.Equal(route.LengthMeters, split.ProviderMeters);
        var start = DateTimeOffset.UnixEpoch;
        var schedule = DrivingSchedule.WithoutStops(start, split.Segments.Select(s => s.Duration));
        Assert.Equal(start + route.Duration, schedule.Arrival);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task ErrorsNeverRetryAsCarOrEchoBody(int status)
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
        { Content = new StringContent("sensitive-body") }));
        using var http = Http(handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new TruckRouteClient(http, "dummy").CalculateAsync(Request, default));
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.DoesNotContain("sensitive-body", error.ToString());
        Assert.Contains("transportMode=truck", Assert.Single(handler.Calls).Query);
    }

    [Fact]
    public async Task InFlightCancellationReachesHandler()
    {
        using var cancel = new CancellationTokenSource();
        var handler = new Handler(async ct =>
        {
            cancel.Cancel();
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            return new HttpResponseMessage();
        });
        using var http = Http(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new TruckRouteClient(http, "dummy").CalculateAsync(Request, cancel.Token));
        Assert.Single(handler.Calls);
    }

    [Theory]
    [InlineData("bad-json")]
    [InlineData("{\"routes\":[]}")]
    [InlineData("{\"routes\":[{\"sections\":[]}]}")]
    public async Task RejectMissingRoutes(string json)
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) }));
        using var http = Http(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new TruckRouteClient(http, "dummy").CalculateAsync(Request, default));
        Assert.Single(handler.Calls);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public async Task RejectOffsetsOutsideSectionEdges(int offset)
    {
        var json = "{\"routes\":[" + Route.Replace("\"offset\":1", $"\"offset\":{offset}") + "]}";
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) }));
        using var http = Http(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new TruckRouteClient(http, "dummy").CalculateAsync(Request, default));
    }

    [Fact]
    public void TruncatedPolylineIsRejected()
    {
        Assert.Throws<FormatException>(() => RouteCast.Api.Routing.FlexiblePolylineDecoder.DecodeGeometry("BBA"));
    }

    [Fact]
    public async Task RejectInvalidProfileBeforeSending()
    {
        var handler = new Handler(_ => throw new Exception());
        using var http = Http(handler);
        var client = new TruckRouteClient(http, "dummy");
        foreach (var request in new[] { Request with { Alternatives = 3 },
            Request with { Vehicle = Request.Vehicle with { HeightCm = 0 } },
            Request with { Vehicle = Request.Vehicle with { CurrentWeightKg = 33000 } } })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.CalculateAsync(request, default));
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData("BRAAUAKU")]
    [InlineData("BhBAAUAKU")]
    [InlineData("BhDAAUAKU")]
    public void OtherDimensionsAreNotElevation(string encoded)
    {
        var points = RouteCast.Api.Routing.FlexiblePolylineDecoder.DecodeGeometry(encoded);
        Assert.Equal(0.5, points[1].Longitude);
        Assert.All(points, p => Assert.Null(p.ElevationMeters));
    }

    [Fact]
    public async Task OnlyUnblockedAlternativeSurvives()
    {
        var json = "{\"routes\":[" + Route + "," + Route.Replace("critical", "warning") + "]}";
        using var http = Http(new Handler(_ => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) })));
        var routes = await new TruckRouteClient(http, "dummy").CalculateAsync(Request, default);
        Assert.Same(routes.Alternatives[0], Assert.Single(routes.UnblockedRoutes));
    }

    [Fact]
    public async Task TimeoutDoesNotEchoTransportDetails()
    {
        using var http = Http(new Handler(_ => throw new OperationCanceledException("sensitive")));
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            new TruckRouteClient(http, "dummy").CalculateAsync(Request, default));
        Assert.DoesNotContain("sensitive", error.ToString());
    }

    [Fact]
    public async Task RequestedCancellationIsSanitized()
    {
        using var cancel = new CancellationTokenSource();
        using var http = Http(new Handler(_ =>
        {
            cancel.Cancel();
            throw new OperationCanceledException("private-url");
        }));
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new TruckRouteClient(http, "dummy").CalculateAsync(Request, cancel.Token));
        Assert.Equal(cancel.Token, error.CancellationToken);
        Assert.DoesNotContain("private-url", error.ToString());
    }
}
