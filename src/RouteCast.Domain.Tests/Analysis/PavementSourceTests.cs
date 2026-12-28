using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RouteCast.Api.Pavement;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class PavementSourceTests
{
    private readonly TestClock clock = new(DateTimeOffset.UnixEpoch);
    private static string Ref(int i) => $"here:cm:segment:{i}#+0..1";
    private static RouteSection Section(int segments, int first = 0, params string[]? attributes) => new(
        [.. Enumerable.Range(0, segments * 2 + 1).Select(i => new Position(0, (first * 2 + i) * .01, 100))], segments * 2224,
        TimeSpan.FromMinutes(segments), [.. Enumerable.Range(0, segments).Select(i => new RoadSpan(i * 2, null, Ref(first + i), attributes?.ToImmutableArray(), null))]);

    private sealed class Memory : Dictionary<string, PavementPiece[]>, IPavementStore
    {
        public Task<Dictionary<string, PavementPiece[]>> LoadAsync(IReadOnlyCollection<string> references, CancellationToken ct) =>
            Task.FromResult(this.Where(x => references.Contains(x.Key)).ToDictionary());
        public Task SaveAsync(IReadOnlyDictionary<string, PavementPiece[]> pieces, CancellationToken ct)
        {
            foreach (var (key, value) in pieces) this[key] = value;
            return Task.CompletedTask;
        }
    }

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> answer, out WeatherHandler handler) =>
        new(handler = new WeatherHandler((r, _) => Task.FromResult(answer(r)))) { BaseAddress = new("https://surface.invalid/") };

    private static HttpResponseMessage Matched(HttpRequestMessage request, Func<int, object> point, params object[] edges)
    {
        var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement;
        int count = body.GetProperty("encoded_polyline").GetString()!.Count(c => c - 63 < 0x20) / 2;
        return new() { Content = JsonContent.Create(new { edges, matched_points = Enumerable.Range(0, count).Select(point) }) };
    }

    private static HttpResponseMessage AllPaved(HttpRequestMessage request) => Matched(request, i => new
    { type = "matched", edge_index = 0, distance_along_edge = 0.0, distance_from_trace_point = 0.0 }, new { length = 1.0, unpaved = false });

    [Theory]
    [InlineData(200, 200, 1, 0, true)]
    [InlineData(429, 200, 1, 1, true)]
    [InlineData(403, 200, 1, 1, true)]
    [InlineData(429, 503, 1, 1, null)]
    public async Task SecondProviderAnswersAndNothingIsAssumed(int here, int second, int hereCalls, int secondCalls, bool? paved)
    {
        using var first = Client(_ => new((HttpStatusCode)here)
        {
            Content = JsonContent.Create(new
            {
                segments = new[]
            { new { segmentRef = Ref(0), attributes = new Dictionary<string, object> { ["LINK_ATTRIBUTE_FCN"] = new[] { new Dictionary<string, string> { ["PAVED"] = "Y" } } } } }
            })
        }, out var a);
        using var other = Client(r => second == 200 ? AllPaved(r) : new((HttpStatusCode)second), out var b);
        var store = new Memory();
        PavementSource Source() => new([new HereMapAttributes(first, "fixture"), new ValhallaSurface(other, clock, new())], store, cooldown);
        var result = await Source().GetAsync([Section(1, 0, null)], default);
        Assert.Equal((hereCalls, secondCalls), (a.Calls, b.Calls));
        if (paved == null)
        {
            Assert.Empty(result.Intervals);
            Assert.Empty(store);
            Assert.Equal(1, result.Unrequested);
            return;
        }
        var piece = Assert.Single(result.Intervals[Ref(0)]);
        Assert.Equal(paved, piece.Paved);
        if (here != 200) Assert.Contains("Valhalla", piece.Source);
        await Source().GetAsync([Section(1, 0, null)], default);
        Assert.Equal((hereCalls, secondCalls), (a.Calls, b.Calls));
        await Source().GetAsync([Section(1, 5, null)], default);
        Assert.Equal(here == 200 ? 2 : 1, a.Calls);
    }

    private readonly PavementCooldown cooldown = new(new TestClock(DateTimeOffset.UnixEpoch));

    [Fact]
    public async Task RouteItselfTellsWhereThePavementEnds()
    {
        using var http = Client(AllPaved, out var handler);
        var store = new Memory { [Ref(0)] = [new(0, 1, false, false, "older")] };
        RouteSection[] sections = [Section(1, 0, "dividedRoad"), Section(1, 1, "dirtRoad"), Section(1, 2, null)];
        var result = await new PavementSource([new ValhallaSurface(http, clock, new())], store, cooldown).GetAsync(sections, default);
        Assert.Equal([true, false, true], Enumerable.Range(0, 3).Select(i => Assert.Single(result.Intervals[Ref(i)]).Paved));
        Assert.Equal(["HERE", "HERE"], Enumerable.Range(0, 2).Select(i => result.Intervals[Ref(i)][0].Source));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task SurfaceFollowsTheMatchedEdges()
    {
        using var http = Client(r => Matched(r, i => i switch
        {
            <= 2 => new { type = "matched", edge_index = 0L, distance_along_edge = i / 2.0, distance_from_trace_point = 1.0 },
            <= 4 => new { type = "matched", edge_index = 1L, distance_along_edge = (i - 2) / 2.0, distance_from_trace_point = 1.0 },
            _ => new { type = "unmatched", edge_index = (long)uint.MaxValue, distance_along_edge = 0.0, distance_from_trace_point = 0.0 }
        }, new { length = 1.112, surface = "paved" }, new { length = 1.112, surface = "gravel" }), out _);
        var section = Section(2);
        var result = await new ValhallaSurface(http, clock, new()).GetAsync([section], new HashSet<string> { Ref(0), Ref(1) }, default);
        Assert.Equal("Partial", result.Status);
        var known = result.Intervals[Ref(0)];
        Assert.Equal([true, false], known.Select(p => p.Paved));
        Assert.Equal(.5, known[0].End, 3);
        Assert.Null(Assert.Single(result.Intervals[Ref(1)]).Paved);
        var road = Assert.Single(RoadClassification.ForRoute([section], RouteSegmenter.Split([section]),
            new Dictionary<string, bool>(), result.Intervals));
        Assert.False(road.FullCoverage);
        Assert.Equal(2224, road.UnknownMeters, 0);
    }

    [Theory]
    [InlineData(2.224, true)]
    [InlineData(6.0, false)]
    public async Task PointOutsideTheMapIsAskedAgainWithoutIt(double kilometers, bool closed)
    {
        int calls = 0;
        using var http = Client(r =>
        {
            bool first = ++calls == 1;
            return Matched(r, i => first && i == 3
                ? new { type = "unmatched", edge_index = (long)uint.MaxValue, distance_along_edge = 0.0, distance_from_trace_point = 0.0 }
                : new
                {
                    type = "matched", edge_index = 0L,
                    distance_along_edge = (first || i < 3 ? i : i + 1) / 4.0, distance_from_trace_point = 1.0
                }, new { length = kilometers, surface = "paved" });
        }, out _);
        var result = await new ValhallaSurface(http, clock, new()).GetAsync([Section(2)], new HashSet<string> { Ref(0), Ref(1) }, default);
        Assert.Equal(2, result.Calls);
        Assert.Equal(closed ? "Matched" : "Partial", result.Status);
        Assert.True(Assert.Single(result.Intervals[Ref(1)]).Paved);
        Assert.Equal(closed, result.Intervals[Ref(0)].All(p => p.Paved == true));
        Assert.Equal((0d, 1d), (result.Intervals[Ref(0)][0].Start, result.Intervals[Ref(0)][^1].End));
    }

    [Fact]
    public async Task LongRoutesAreCutAndSharedStretchesAskedOnce()
    {
        using var http = Client(AllPaved, out var handler);
        var provider = new ValhallaSurface(http, clock, new(ChunkMeters: 10000));
        var wanted = Enumerable.Range(0, 30).Select(Ref).ToHashSet();
        var result = await provider.GetAsync([Section(20), Section(20, 10)], wanted, default);
        Assert.Equal(30, result.Intervals.Count);
        Assert.Equal("Matched", result.Status);
        Assert.Equal(6, handler.Calls);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        Assert.Equal("Timeout", (await provider.GetAsync([Section(1, 0, null)], wanted, stopped.Token)).Status);
    }
}
