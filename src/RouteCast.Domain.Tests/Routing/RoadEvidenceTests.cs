using RouteCast.Domain.Routing;
using Xunit;

namespace RouteCast.Domain.Tests.Routing;

public class RoadEvidenceTests
{
    private static Position P(double x, double? z = null) => new(0, x / 6371008.8 * 180 / Math.PI, z);
    private static TimeSpan T(long ticks) => TimeSpan.FromTicks(ticks);

    [Fact]
    public void LocalLengthsAndPartialResidualControlCuts()
    {
        var section = new RouteSection([P(0), P(10000), P(40000)], 70000, T(10),
            [new(0, T(3), "a", ["dirtRoad", "dirtRoad", "bridge"], 50000), new(1, T(7), "b", [], 20000)]);
        foreach (bool partial in new[] { true, false })
        {
            var spans = partial ? section.Spans.SetItem(1, section.Spans[1] with { LengthMeters = null }) : section.Spans;
            var parts = RouteSegmenter.Split([section with { Spans = spans }]).Segments;
            Assert.Equal(2, parts.Length);
            Assert.Equal(10000, parts[0].GeometryMeters);
            Assert.Equal(!partial, parts[0].ConfirmedRoadLimit);
            Assert.Equal(T(3), parts[0].Duration);
            Assert.Equal(TimingSource.Local, parts[1].Timing);
            Assert.Equal(20000, parts[1].ProviderMeters);
            var evidence = RoadEvidence.Coverage(parts[0]);
            Assert.Equal(10000, evidence.OverlappingMeters);
            Assert.Equal(10000, evidence.GeometryMeters["dirtRoad"]);
            Assert.Equal(30000, RoadEvidence.Coverage(parts[1]).EmptyFlagsMeters);
        }
    }

    [Fact]
    public void SlicesPartitionOneOriginalSpan()
    {
        var section = new RouteSection([P(0), P(90000)], 120000, T(31), [new(0, T(31), "a", ["bridge"], 120000)]);
        var parts = RouteSegmenter.Split([section]).Segments;
        Assert.Equal(new double[] { 50000, 50000, 20000 }, parts.Select(s => s.ProviderMeters));
        Assert.Equal(31, parts.Sum(s => s.Duration.Ticks));
        Assert.Equal(90000, parts.Sum(s => RoadEvidence.Coverage(s).GeometryMeters["bridge"]));
        Assert.All(parts, part =>
        {
            Assert.False(part.ConfirmedRoadLimit);
            var slice = Assert.Single(part.Spans);
            Assert.Equal(1, slice.EndOffset);
            Assert.Equal(90000, slice.OriginalEndMeters);
            Assert.Equal("a", slice.SegmentRef);
            Assert.Equal(part.GeometryMeters, slice.EndMeters - slice.StartMeters);
        });
    }

    [Fact]
    public void UnknownPrefixAndEntireEstimatedIntervalAtAnchor()
    {
        var section = new RouteSection([P(0), P(10000), P(30000), P(50000), P(100000)], 100000, T(100),
            [new(1, T(20)), new(2), new(3, T(50))]);
        var parts = RouteSegmenter.Split([section]).Segments;
        Assert.True(parts[0].EstimatedDuration);
        Assert.False(parts[1].EstimatedDuration);
        Assert.Equal(T(50), parts[0].Duration);
        Assert.Equal(50000, RoadEvidence.Coverage(parts[0]).UnknownMeters);
        Assert.Equal(0, parts[0].Spans[0].Offset);
        Assert.Equal(1, parts[0].Spans[0].EndOffset);
    }

    [Fact]
    public void FinalMissingIntervalAndConflictsAreVisible()
    {
        var section = new RouteSection([P(0), P(50000), P(60000)], 60000, T(11),
            [new(0, T(8)), new(1)]);
        var route = RouteSegmenter.Split([section, section with { Spans = [new(0, T(12), LengthMeters: 50000)] }]);
        Assert.Equal(1, Assert.Single(route.DisconnectedSections));
        Assert.Equal(TimingSource.Local, route.Segments[0].Timing);
        Assert.Equal(TimingSource.Estimated, route.Segments[1].Timing);
        Assert.Equal(T(3), route.Segments[1].Duration);
        Assert.Equal(TimingSource.Conflict, route.Segments[2].Timing);
        Assert.Equal(DistanceSource.Conflict, route.Segments[2].DistanceSource);
        Assert.Equal(22, route.Segments.Sum(s => s.Duration.Ticks));
    }

    [Theory]
    [InlineData(2999, 200, 0)]
    [InlineData(3000, 150, 0)]
    [InlineData(3000, 151, 1)]
    [InlineData(3000, -151, 1)]
    [InlineData(6000, 360, 3)]
    public void StrictGradeInclusiveDistance(double x, double rise, int candidates)
    {
        var profile = RoadEvidence.Profile(new([P(0, 0), P(x, rise)], x, T(1), []));
        Assert.Equal(candidates, profile.Windows.Count(w => w.AbsoluteCandidate));
        Assert.Equal(candidates, profile.Windows.Count(w => rise > 0 ? w.UphillCandidate : w.DownhillCandidate));
    }

    [Fact]
    public void VariationAndNetSlopeDifferAndMissingSamplesBreakContinuity()
    {
        var profile = RoadEvidence.Profile(new([P(0, 0), P(1500, 100), P(3000, 0), P(3500), P(7000, 500)],
            7000, T(10), []));
        Assert.True(profile.HasGaps);
        var window = Assert.Single(profile.Windows);
        Assert.True(window.AbsoluteCandidate);
        Assert.Equal(0, window.SignedPercent);
    }

    [Fact]
    public void LongerAscentCanExceedThresholdEvenWhenAllMinimumWindowsFail()
    {
        var profile = RoadEvidence.Profile(new([P(0, 0), P(1000, 110), P(3000, 110), P(4000, 220)],
            4000, T(10), []));
        var candidate = Assert.Single(profile.Windows, w => w.UphillCandidate);
        Assert.Equal(5.5, candidate.SignedPercent);
        Assert.Equal(4000, candidate.EndMeters - candidate.StartMeters);
    }

    [Fact]
    public void SummaryShareConservesTotalsAcrossManyCuts()
    {
        var route = RouteSegmenter.Split([new([P(0), P(1222333)], 1500000, T(100001), [])]);
        Assert.Equal(30, route.Segments.Length);
        Assert.All(route.Segments, s =>
        {
            Assert.InRange(s.ProviderMeters, 49999.999999, 50000);
            Assert.True(s.GeometryMeters <= 50000);
            Assert.Equal(DistanceSource.SummaryShare, s.DistanceSource);
        });
        Assert.Equal(1500000, route.Segments.Sum(s => s.ProviderMeters), 6);
        Assert.Equal(100001, route.Segments.Sum(s => s.Duration.Ticks));
    }
}
