using Xunit;
using RouteCast.Domain.Routing;
using static RouteCast.Domain.Routing.RouteSegmenter;

namespace RouteCast.Domain.Tests.Routing;

public class RouteSegmenterTests
{
    private static Position Point(double meters) => new(0, meters / 6371008.8 * 180 / Math.PI);
    private static RouteSection Section(double meters) =>
        new([Point(0), Point(meters)], meters, TimeSpan.FromTicks(1234567891), []);

    [Theory]
    [InlineData(49999, 1)]
    [InlineData(50000, 1)]
    [InlineData(50001, 2)]
    [InlineData(120000, 3)]
    public void LongEdgeConservesTotals(double meters, int count)
    {
        var section = Section(meters);
        var route = Split([section]);
        Assert.Equal(count, route.Segments.Length);
        Assert.Equal(section.Geometry[0], route.Segments[0].Geometry[0]);
        Assert.Equal(section.Geometry[^1], route.Segments[^1].Geometry[^1]);
        Assert.Equal(section.Duration.Ticks, route.Segments.Sum(s => s.Duration.Ticks));
        Assert.Equal(meters, route.Segments.Sum(s => s.GeometryMeters), 6);
        Assert.Equal(count > 1, route.Segments[0].EstimatedDuration);
        for (int i = 0; i < count; i++)
        {
            var segment = route.Segments[i];
            Assert.True(segment.GeometryMeters is > 0 and <= 50000);
            Assert.True(segment.Duration > TimeSpan.Zero);
            Assert.Equal(segment.GeometryMeters, Distance(segment.Geometry[0], segment.Geometry[^1]), 6);
            if (i > 0) Assert.Equal(route.Segments[i - 1].Geometry[^1], segment.Geometry[0]);
        }
    }

    [Fact]
    public void OffsetsReferToOriginalGeometryEvenWithRepeatedPoints()
    {
        var section = new RouteSection([Point(0), Point(0), Point(20000), Point(80000), Point(80000)],
            95000, TimeSpan.FromMinutes(10),
            [new(0, TimeSpan.FromMinutes(8), "a"), new(2, TimeSpan.FromMinutes(2), "b", ["dirtRoad"])]);
        var result = Split([section]);
        Assert.Equal(-15000, result.DistanceDifferenceMeters, 5);
        Assert.Equal(524.2105263, result.Segments[0].Duration.TotalSeconds, 7);
        Assert.Equal(75.7894737, result.Segments[1].Duration.TotalSeconds, 7);
        Assert.Equal(50000, result.Segments[0].ProviderMeters);
        Assert.All(result.Segments, s => Assert.False(s.ConfirmedRoadLimit));
        Assert.Equal(3, result.Segments[0].Geometry.Length);
        Assert.Equal(2, result.Segments[1].Geometry.Length);
        Assert.Equal(2, Assert.Single(result.Segments[1].Spans).Offset);
        Assert.Equal("dirtRoad", result.Segments[1].Spans[0].Attributes!.Value[0]);
    }

    [Fact]
    public void PartialLocalDurationsOnlyAllocateRemainingTime()
    {
        var section = new RouteSection([Point(0), Point(20000), Point(80000)], 80000,
            TimeSpan.FromMinutes(10), [new(0, TimeSpan.FromMinutes(8)), new(1)]);
        var parts = Split([section]).Segments;
        Assert.Equal(TimeSpan.FromMinutes(9), parts[0].Duration);
        Assert.True(parts[0].EstimatedDuration);
        Assert.Equal(TimeSpan.FromMinutes(1), parts[1].Duration);
    }

    [Fact]
    public void InconsistentTimingsAreReported()
    {
        var section = Section(60000) with { Spans = [new(0, TimeSpan.FromSeconds(1))] };
        var result = Split([section]);
        Assert.Equal(0, Assert.Single(result.InconsistentTimingSections));
        Assert.All(result.Segments, s => Assert.True(s.EstimatedDuration));
        Assert.Equal(section.Duration.Ticks, result.Segments.Sum(s => s.Duration.Ticks));
    }

    [Fact]
    public void AntimeridianAndElevation()
    {
        var section = Section(100000) with { Geometry = [new(0, 179.5, 10), new(0, -179.5, 100)] };
        var parts = Split([section]).Segments;
        Assert.Equal(3, parts.Length);
        Assert.True(parts[0].Geometry[^1].Longitude > 179.5);
        Assert.InRange(parts[0].Geometry[^1].ElevationMeters!.Value, 50, 51);
        Assert.Null(Split([Section(60000)]).Segments[0].Geometry[^1].ElevationMeters);
    }

    [Fact]
    public void RejectDegenerateGeometryAndOffsets()
    {
        Assert.Throws<ArgumentException>(() => Split([]));
        Assert.Throws<ArgumentException>(() => Split([Section(0)]));
        Assert.Throws<ArgumentException>(() => Split([Section(1) with { Spans = [new(1)] }]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Split([Section(1) with { Geometry = [new(0, double.NaN), new(0, 0)] }]));
    }
}
