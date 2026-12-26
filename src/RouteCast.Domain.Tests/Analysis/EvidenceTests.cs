using System.Text.Json;
using RouteCast.Api.Pavement;
using RouteCast.Api.Analysis;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using RouteCast.Domain.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class EvidenceTests
{
    private const string Id = "here:cm:segment:123#+";
    private const string Ref = Id + "0..1";

    [Fact]
    public void ContextAndMetadata()
    {
        using var doc = JsonDocument.Parse("""{"refReplacements":{"0":":1742895365354:","1":"here:cm:segment"}}""");
        var expanded = SegmentReference.Expand("$0:7:$1:123#+0..1,-15.8,-47.9,223,4", doc.RootElement);
        var r = Assert.IsType<SegmentReference>(SegmentReference.Parse(expanded));
        Assert.Equal(Ref, r.Projection);
        Assert.Equal(",-15.8,-47.9,223,4", r.Metadata);
        Assert.False(r.Matches(SegmentReference.Parse(":123::7:" + Ref)!));
        Assert.Null(SegmentReference.Expand("$2", doc.RootElement));
        Assert.Null(SegmentReference.Parse(Ref.Replace("cm", "xs1")));
        Assert.Null(SegmentReference.Parse(Ref.Replace("segment", "link")));
    }

    private static HttpClient Reply(string json, int status = 200) => new(new WeatherHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(json) })));

    [Fact]
    public async Task GapsAreNotRoundedAway()
    {
        object Row(string offsets, string state) => new
        {
            segmentRef = Id + offsets,
            attributes = new { LINK_ATTRIBUTE_FCN = new[] { new { PAVED = state } } }
        };
        using var http = Reply(JsonSerializer.Serialize(new
        {
            segments = new[] {
            Row("0..0.35066", "Y"), Row("0.35067..0.71976", "N"), Row("0.71977..1", "Y") }
        }));
        var result = await new HereMapAttributes(http, "fixture").GetAsync([Ref], default);
        var pieces = result.Intervals[Ref];
        Assert.Equal(5, pieces.Length);
        Assert.Equal(.00002, pieces.Where(p => p.Source == "Gap").Sum(p => p.End - p.Start), 9);
        var road = Classify(0, pieces);
        Assert.Equal(RoadType.SingleCarriageway, road.Type);
        Assert.False(road.FullCoverage);
        Assert.Equal(.08, road.UnknownMeters, 5);
        var versions = await new HereMapAttributes(http, "fixture").GetAsync([":1::7:" + Ref, ":2::7:" + Ref], default);
        Assert.All(versions.Intervals.Values, rows => Assert.Null(Assert.Single(rows).Paved));
    }

    [Fact]
    public async Task BatchesStopOnBudgetCancellationOrThrottle()
    {
        var refs = Enumerable.Range(0, 65).Select(i => $"here:cm:segment:{i}#+0..1").ToArray();
        using var http = Reply("""{"segments":[]}""");
        var map = new HereMapAttributes(http, "fixture");
        Assert.Equal(2, (await map.GetAsync(refs.Concat(refs), default)).Calls);
        Assert.Equal(1, (await new HereMapAttributes(http, "fixture", 1).GetAsync(refs, default)).Unrequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => map.GetAsync(refs, new(true)));
        using var limited = Reply("""{"code":"Limit","message":"ignored"}""", 429);
        var error = await new HereMapAttributes(limited, "fixture").GetAsync(refs, default);
        Assert.Equal(1, error.Calls);
        Assert.Equal("Limit", error.ErrorCode);
    }

    private static Position Point(double meters, double? z) => new(0, meters / 6371008.8 * 180 / Math.PI, z);
    private static RoadClassification Classify(double? z, PavementPiece[] pieces)
    {
        RouteSection[] sections = [new([Point(0, 0), Point(4000, z)], 4000, TimeSpan.FromMinutes(5),
            [new(0, null, Ref, [], 4000)])];
        return RoadClassification.ForRoute(sections, RouteSegmenter.Split(sections), new Dictionary<string, bool>(),
            new Dictionary<string, PavementPiece[]> { [Ref] = pieces })[0];
    }

    [Theory]
    [InlineData(220)]
    [InlineData(-220)]
    public void HillCrossesCut(double rise)
    {
        RouteSection[] sections = [new([Point(0, 0), Point(48000, 0), Point(52000, rise)], 52000,
            TimeSpan.FromHours(1), [new(0, null, Ref, [], 52000)])];
        var roads = RoadClassification.ForRoute(sections, RouteSegmenter.Split(sections),
            new Dictionary<string, bool> { [Ref] = true }, new Dictionary<string, PavementPiece[]>());
        Assert.True(roads[0].NetSlope);
        Assert.Equal(RoadType.Mountain, roads[1].Type);
        Assert.Equal(52000, roads.Sum(r => r.Meters.Values.Sum()), 4);
    }

    [Fact]
    public void StrictSlopeAndConflict()
    {
        PavementPiece[] paved = [new(0, 1, true, false, "fixture")];
        Assert.Equal(RoadType.SingleCarriageway, Classify(200, paved).Type);
        Assert.Equal("ElevationGap", Classify(null, paved).Reason);
        Assert.Equal("OverlappingEvidence", Classify(250, [paved[0] with { Paved = false }]).Reason);
    }

    [Fact]
    public void MidpointCanMissAnExtremeAtTheStart()
    {
        var hour = TimeSpan.FromHours(1);
        var path = RouteSegmenter.Split([new([Point(0, 0), Point(15000, 0)], 15000, hour, [])]);
        var when = DateTimeOffset.UnixEpoch;
        var option = DepartureCandidates.From(DrivingSchedule.WithoutStops(when, [hour]), when, 0).Single();
        double Rain(bool dense, bool triple = false) => new RouteSampling(path.Segments, dense: dense, triple: triple).Samples(option)
            .Max(sample => sample.Cell.Longitude < .05m ? 80d : 0d);
        Assert.Equal(80, Rain(true));
        Assert.Equal(0, Rain(false));
        Assert.Equal(80, Rain(false, true));
        var refined = HybridSampling.Refine([new([Point(0, 0), Point(15000, 0)], 15000, hour, [])], path);
        Assert.Empty(refined);
        Assert.Contains(new RouteSampling(path.Segments, dense: false, triple: true, refined: refined).Samples(option),
            s => s.Cell.Longitude < .05m);
    }

    [Fact]
    public void DistantGapDoesNotEraseCompleteSection()
    {
        RouteSection[] sections = [new([Point(0, 0), Point(50000, 0), Point(85000, 0), Point(90000, null),
            Point(100000, 0)], 100000, TimeSpan.FromHours(2), [new(0, null, Ref, [], 100000)])];
        var roads = RoadClassification.ForRoute(sections, RouteSegmenter.Split(sections),
            new Dictionary<string, bool> { [Ref] = true }, new Dictionary<string, PavementPiece[]>());
        Assert.Equal(RoadType.SingleCarriageway, roads[0].Type);
        Assert.Equal("ElevationGap", roads[1].Reason);
        Assert.All(roads, r => Assert.Equal(50000, r.UnknownMeters + r.Meters.Values.Sum(), 4));
    }

    [Theory]
    [InlineData(.45)]
    [InlineData(.55)]
    [InlineData(-1)]
    [InlineData(1.1)]
    public void RejectOverlapOrHole(double start) =>
        Assert.Throws<ArgumentException>(() => Classify(0,
            [new(0, .5, true, false, "test"), new(start, 1, false, false, "test")]));

    [Fact]
    public void ThreePointsRespectRestAndHourButCanMissLocalRain()
    {
        var when = DateTimeOffset.UnixEpoch.AddMinutes(45);
        var duration = TimeSpan.FromHours(2);
        var path = RouteSegmenter.Split([new([Point(0, 0), Point(40000, 2200)], 40000, duration,
            [new(0, duration, Ref, [], 40000)])]);
        Assert.Equal(RoadType.Mountain, RoadClassification.Resolve(path.Segments[0],
            new Dictionary<string, bool> { [Ref] = true }).Type);
        var option = new DepartureCandidate(when, when.AddHours(3), TimeSpan.Zero, true,
            [new(JourneyActivity.Driving, 0, TimeSpan.Zero, when, when.AddHours(1)),
             new(JourneyActivity.Meal, 0, TimeSpan.FromHours(1), when.AddHours(1), when.AddHours(2)),
             new(JourneyActivity.Driving, 0, TimeSpan.FromHours(1), when.AddHours(2), when.AddHours(3))]);
        var samples = new RouteSampling(path.Segments, dense: false, triple: true).Samples(option).ToArray();
        Assert.Equal(3, samples.Select(s => s.Cell).Distinct().Count());
        Assert.Equal(duration.Ticks, samples.Sum(s => s.DrivingDuration.Ticks));
        Assert.All(samples, s =>
        {
            Assert.True(s.StartUtc + s.DrivingDuration <= s.HourUtc.AddHours(1));
            Assert.True(s.StartUtc + s.DrivingDuration <= when.AddHours(1) || s.StartUtc >= when.AddHours(2));
        });
        Assert.DoesNotContain(samples, s => s.Cell.Longitude == .075m);
        RouteSection[] sections = [new([Point(0, 0), Point(40000, 2200)], 40000, duration,
            [new(0, duration, Ref, [], 40000)])];
        var hybrid = new RouteSampling(path.Segments, dense: false, triple: true,
            refined: HybridSampling.Refine(sections, path));
        Assert.Contains(hybrid.Samples(option), s => s.Cell.Longitude == .075m);
        sections[0] = sections[0] with { Geometry = [Point(0, 0), Point(40000, null)] };
        Assert.Contains(0, HybridSampling.Refine(sections, RouteSegmenter.Split(sections)));
        Assert.Contains(new RouteSampling(path.Segments).Samples(option), s => s.Cell.Longitude == .075m);
    }
}
