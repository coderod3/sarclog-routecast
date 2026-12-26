using System.Text.Json;
using RouteCast.Demo;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Tests.Weather;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Analysis;

public class LongRouteTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private readonly SyntheticSource data;
    private readonly ForecastCache cache;
    private readonly AnalysisService service;

    private readonly ITestOutputHelper log;

    public LongRouteTests(ITestOutputHelper log)
    {
        this.log = log;
        var clock = new TestClock(Now);
        data = new SyntheticSource(clock);
        cache = new ForecastCache(data, clock, capacity: 131072);
        service = Fixtures.Analysis(new OpenRoutes(data), data, cache);
    }

    private sealed class OpenRoutes(SyntheticSource source) : IRouteSource
    {

        public async Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct) =>
            (await source.RoutesAsync(input, ct)).Select(r => r with { Blocked = false, Notices = [] }).ToArray();
    }

    private static AnalysisInput Request(double meters, bool stops = false) => new(
        new(0, 0), new(0, meters / 6371008.8 * 180 / Math.PI), new(350, 240, 900, 14000, 9500),
        new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
        Now.AddDays(stops ? 8 : 4), stops);

    public void Dispose() => cache.Dispose();

    [Theory]
    [InlineData(1500000, false)]
    [InlineData(1500000, true)]
    [InlineData(3999999, false)]
    [InlineData(3999999, true)]
    public async Task HybridCoverage(int meters, bool stops)
    {
        var input = Request(meters, stops);
        foreach (var warm in new[] { false, true })
        {
            var start = GC.GetTotalAllocatedBytes(true);
            var report = await service.AnalyzeAsync(input, Now, default);
            var allocated = GC.GetTotalAllocatedBytes(true) - start;
            var d = report.Diagnostics;
            var candidates = report.Routes.SelectMany(r => r.Candidates).ToArray();
            var covered = candidates.Count(c => c.Segments.Length > 0 && c.Segments.All(s => s.Weather == s.Driving));
            log.WriteLine($"m={meters} stops={stops} warm={warm} policy={d.Policy} cells={d.Cells} keys={d.Keys} " +
                $"samples={d.Samples} calls={d.ForecastCalls} ms={d.Milliseconds} allocated={allocated} " +
                $"bytes={JsonSerializer.SerializeToUtf8Bytes(report).Length} covered={covered}/{candidates.Length}");
            Assert.Equal(3, report.Routes.Length);
            Assert.Equal(meters, report.Routes[0].Meters, 4);
            Assert.All(report.Routes, r => Assert.Equal(stops ? 7 : 13, r.Candidates.Length));
            Assert.Equal(candidates.Length, covered);
            Assert.Equal(warm ? 0 : d.Cells, d.ForecastCalls);
            Assert.NotEmpty(report.Best);
        }
    }

    [Fact]
    public async Task DistanceHasNoFixedLimit()
    {
        var input = Request(4300000, stops: true);
        var report = await service.AnalyzeAsync(input, Now, default);
        Assert.All(report.Routes, r =>
        {
            Assert.True(r.Meters > 4000000);
            Assert.Equal(7, r.Candidates.Length);
            Assert.All(r.Candidates, c => Assert.Equal(r.Driving.Ticks, c.Segments.Sum(s => s.Driving.Ticks)));
        });
    }

    [Fact]
    public async Task OneMetreSummaryDiscrepancyAtLimitPreservesDrivingTime()
    {
        var input = Request(3999999);
        var route = (await data.RoutesAsync(input, default))[0];
        var section = route.Sections[0] with { ProviderMeters = 4000000 };
        var report = await service.AnalyzeAsync(input, Now, default, [route with { Sections = [section] }]);
        var result = Assert.Single(report.Routes);
        Assert.Equal(section.Duration, result.Driving);
        Assert.All(result.Candidates, c =>
        {
            Assert.All(c.Segments, s => Assert.True(s.Driving > TimeSpan.Zero));
            Assert.Equal(section.Duration.Ticks, c.Segments.Sum(s => s.Driving.Ticks));
        });
    }

    [Fact]
    public async Task DailyStopsExceedWeek()
    {
        var input = Request(3999999, true) with { DailyHours = 5 };
        var report = await service.AnalyzeAsync(input, Now, default);
        Assert.All(report.Routes, r => Assert.True(r.BeyondSevenDays));
        Assert.Empty(report.Best);
        Assert.Equal(0, report.Diagnostics.ForecastCalls);
    }

    [Fact]
    public async Task ForecastEndsDuringTrip()
    {
        var input = Request(3999999) with { Planned = Now.AddDays(14) };
        var report = await service.AnalyzeAsync(input, Now, default);
        Assert.All(report.Routes, r =>
        {
            Assert.False(r.BeyondSevenDays);
            Assert.All(r.Candidates, c => Assert.True(c.BeyondHorizon));
        });
        Assert.Empty(report.Best);
    }
}
