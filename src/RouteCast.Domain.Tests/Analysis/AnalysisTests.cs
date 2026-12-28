using System.Diagnostics;
using RouteCast.Demo;
using RouteCast.Api.Pavement;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Analysis;

public class AnalysisTests(ITestOutputHelper log)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly AnalysisInput Input = new(new(0, 0), new(0, .02), new(350, 240, 900, 14000, 9500),
        new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
        Now.AddHours(8), WindowHours: 0);
    private readonly TestClock clock = new(Now);

    private sealed class Fixture(TestClock clock) : IRouteSource, IHourlyProvider, IPavementProvider
    {
        public string Name => "Fixture";
        public bool Missing, Failure, Beyond, Unknown, Partial, BadProvider;
        public OfficialWeatherWarning? Alert;
        public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            RouteSection Part(double x, int minutes)
            {
                var duration = TimeSpan.FromMinutes(minutes);
                return new([new(0, x, 0), new(0, x + .01, 0)], 1100, duration,
                    [new(0, duration, "a", ["dividedRoad"], 1100)]);
            }
            Itinerary[] routes = [new([Part(0, 175), Part(.01, 160)], false, [])];
            return Task.FromResult(Unknown ? routes.WithoutRoadDetails() : routes);
        }
        public Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct) =>
            Task.FromResult(Fixtures.Surface(wanted, Unknown ? null : true));
        public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            if (Failure) return Task.FromResult(ForecastWindow.Failed(ForecastError.Unavailable));
            var hours = Enumerable.Range(0, Missing || Beyond ? 0 : 24).Where(i => !Partial || i == 8)
                .Select(i => Now.AddHours(i)).ToDictionary(t => t, t => new ForecastHour(t, clock.Now,
                    BadProvider ? "Other" : Name, "UTC", t.Hour == 8 ? 10 : 0, 0, 0, 5000, 20)
                { OfficialWarning = Alert });
            return Task.FromResult(new ForecastWindow(hours, Beyond ? Now : Now.AddDays(1)) { QueryCost = 2 });
        }
    }

    [Fact]
    public async Task PeakAppliesToEntireSegmentAndTotalDenominator()
    {
        var data = new Fixture(clock);
        using var cache = new ForecastCache(data, clock);
        var service = Fixtures.Analysis(data, data, cache);
        var report = await service.AnalyzeAsync(Input, Now, default);
        var c = report.Routes[0].Candidates[0];
        Assert.Equal(TimeSpan.FromMinutes(175), c.Risk.Exposed);
        Assert.Equal(TimeSpan.FromMinutes(335), c.Risk.Driving);
        Assert.Equal(RiskLevel.High, c.Risk.Maximum);
        Assert.Equal(62.53731343283582m, c.Risk.Index!.Value, 14);
        Assert.Equal(63m, Math.Round(c.Risk.Index!.Value));
        Assert.True(c.Comparable);
        Assert.False(c.Confirmed);
        Assert.Single(report.Best);
        Assert.Equal(2, report.Diagnostics.QueryCost);
        clock.Now = Now.AddHours(1);
        data.Failure = true;
        var stale = await service.AnalyzeAsync(Input, Now, default);
        Assert.Empty(stale.Best);
        Assert.Equal(c.Risk.Index, stale.Routes[0].Candidates[0].Risk.Index);
        Assert.Equal(TimeSpan.Zero, stale.Routes[0].Candidates[0].Segments[0].FreshEssential);
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Unknown")]
    [InlineData("Beyond")]
    [InlineData("Partial")]
    [InlineData("Failure")]
    [InlineData("BadProvider")]
    public async Task RankingRequiresWeatherButNotPavement(string mode)
    {
        var data = new Fixture(clock)
        {
            Missing = mode == "Missing",
            Unknown = mode == "Unknown",
            Beyond = mode == "Beyond",
            Partial = mode == "Partial",
            Failure = mode == "Failure",
            BadProvider = mode == "BadProvider"
        };
        using var cache = new ForecastCache(data, clock);
        var service = Fixtures.Analysis(data, data, cache);
        var report = await service.AnalyzeAsync(Input, Now, default);
        var c = report.Routes[0].Candidates[0];
        Assert.Equal(mode == "Unknown", report.Best.Length > 0);
        if (mode == "Unknown") Assert.Equal(RiskLevel.High, c.Segments[0].MeteorologicalPeak);
        Assert.Equal(mode == "Beyond", c.BeyondHorizon);
        Assert.False(c.ApprovalEvidence);
        Assert.Equal(mode is "Partial" or "Unknown", c.Risk.Index.HasValue);
        if (mode == "Partial") Assert.Equal(TimeSpan.FromMinutes(335), c.Risk.Driving);
        var next = await service.AnalyzeAsync(Input, Now, default);
        Assert.Equal(mode is "Failure" or "BadProvider" ? 1 : 0, next.Diagnostics.ForecastCalls);
    }

    [Theory]
    [InlineData(OfficialWeatherWarning.Yellow, RiskLevel.Moderate)]
    [InlineData(OfficialWeatherWarning.Orange, RiskLevel.High)]
    [InlineData(OfficialWeatherWarning.Red, RiskLevel.Critical)]
    public async Task ExplicitWarnings(OfficialWeatherWarning alert, RiskLevel expected)
    {
        var data = new Fixture(clock) { Alert = alert };
        using var cache = new ForecastCache(data, clock);
        var report = await Fixtures.Analysis(data, data, cache).AnalyzeAsync(Input, Now, default);
        var c = report.Routes[0].Candidates[0];
        Assert.True(c.Confirmed);
        Assert.Equal(expected, c.Segments[1].ObservedLevel);
    }

    [Theory]
    [InlineData(false, 13)]
    [InlineData(true, 7)]
    public async Task DistinctRoutesAndSymmetricTies(bool stops, int count)
    {
        var data = new SyntheticSource(clock);
        using var cache = new ForecastCache(data, clock);
        var service = Fixtures.Analysis(data, data, cache);
        var result = await service.AnalyzeAsync(Input with { WithStops = stops, WindowHours = 6 }, Now, default);
        Assert.Equal(3, result.Routes.Select(r => r.Geometry[0][1]).Distinct().Count());
        Assert.All(result.Routes, r => Assert.Equal(count, r.Candidates.Length));
        Assert.True(result.Routes[2].Blocked);
        Assert.All(result.Routes[2].Candidates, c => { Assert.NotNull(c.Risk.Index); Assert.False(c.ApprovalEvidence); });
        Assert.DoesNotContain(result.Best, b => b.Route == 2);
        var r = result.Routes[0];
        var c = r.Candidates.Single(c => c.Shift == TimeSpan.Zero);
        Assert.True(c.Risk.Index < result.Routes[1].Candidates.Single(c => c.Shift == TimeSpan.Zero).Risk.Index);
        Assert.Equal(2, RouteComparison.Rank([r with { Candidates =
            [c with { Shift = TimeSpan.FromHours(-1) }, c with { Shift = TimeSpan.FromHours(1) }] }]).Length);
        var past = await service.AnalyzeAsync(Input with { Planned = Now.AddHours(-7) }, Now, default);
        Assert.Empty(past.Best);
        Assert.Equal(0, past.Diagnostics.Keys);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.AnalyzeAsync(Input, Now, new(true)));
    }

    [Fact]
    public async Task ValidateBeforeIoAndEnforceBudget()
    {
        var data = new Fixture(clock);
        using var cache = new ForecastCache(data, clock, maxKeys: 2);
        var key = new ForecastKey(new(.025m, .025m, .05m), Now);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.ReadAsync([key, new(new(91, 0, .05m), Now)]));
        await Assert.ThrowsAsync<ArgumentException>(() => cache.ReadAsync([key, key, key]));
        Assert.Equal(ForecastError.Budget, (await cache.ReadAsync([key], maxCalls: 0))[key].Error);
        Assert.Equal(0, cache.Counters.Calls);
    }

    private sealed class SingleRoute(SyntheticSource data) : IRouteSource
    {
        public async Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct) =>
            [(await data.RoutesAsync(input, ct))[0]];
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(true, true, 65536)]
    [InlineData(true, false, 65536)]
    public async Task LongRoute(bool three, bool stops, int capacity = 131072)
    {
        var data = new SyntheticSource(clock);
        using var cache = new ForecastCache(data, clock, capacity: capacity);
        var service = Fixtures.Analysis(three ? data : new SingleRoute(data), data, cache);
        var request = Input with
        {
            Destination = new(0, 1500000 / 6371008.8 * 180 / Math.PI),
            Planned = Now.AddDays(4),
            WithStops = stops,
            WindowHours = 6
        };
        long baseline = GC.GetTotalAllocatedBytes(true);
        var cold = await service.AnalyzeAsync(request, Now, default);
        long allocated = GC.GetTotalAllocatedBytes(true) - baseline;
        var warm = await service.AnalyzeAsync(request, Now, default);
        Assert.Equal(three ? 3 : 1, cold.Routes.Length);
        Assert.Equal(stops ? 7 : 13, cold.Routes[0].Candidates.Length);
        Assert.Equal(1500000, cold.Routes[0].Meters, 4);
        if (capacity == 131072) Assert.Equal(0, warm.Diagnostics.ForecastCalls);
        Assert.Equal(cold.Diagnostics.Cells, cold.Diagnostics.ForecastCalls);
        Assert.NotEmpty(cold.Best);
        log.WriteLine($"policy={cold.Diagnostics.Policy} complete={cold.Routes[0].Candidates.Count(c => c.Comparable)} bytes={System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(cold).Length} allocated={allocated} capacity={capacity} routes={cold.Routes.Length} count={cold.Routes[0].Candidates.Length} cells={cold.Diagnostics.Cells} " +
            $"keys={cold.Diagnostics.Keys} samples={cold.Diagnostics.Samples} cold={cold.Diagnostics.Milliseconds} " +
            $"warm={warm.Diagnostics.Milliseconds} calls={cold.Diagnostics.ForecastCalls}/{warm.Diagnostics.ForecastCalls}");
    }

    private sealed class Delayed : IHourlyProvider
    {
        public string Name => "Delay";
        private int active;
        public int Peak;
        public async Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            lock (this) Peak = Math.Max(Peak, ++active);
            try
            {
                await Task.Delay(1313, ct);
                return new(new Dictionary<DateTimeOffset, ForecastHour>(), Now.AddDays(1));
            }
            finally { lock (this) active--; }
        }
    }

    private sealed class ScaleFact : FactAttribute
    {
        public ScaleFact()
        {
            if (Environment.GetEnvironmentVariable("ROUTECAST_SCALE") != "1") Skip = "Set ROUTECAST_SCALE=1";
        }
    }

    [ScaleFact]
    public async Task ControlledLatency()
    {
        await Task.WhenAll(new[] { 4, 8, 12 }.Select(async n =>
        {
            var provider = new Delayed();
            using var cache = new ForecastCache(provider, clock, concurrency: n);
            var keys = Enumerable.Range(0, 90).Select(i => new ForecastKey(new(0, i, .05m), Now));
            var timer = Stopwatch.StartNew();
            await cache.ReadAsync(keys);
            log.WriteLine($"slots={n} peak={provider.Peak} calls={cache.Counters.Calls} ms={timer.ElapsedMilliseconds}");
            Assert.Equal(n, provider.Peak);
            Assert.Equal(90, cache.Counters.Calls);
        }));
    }

    private sealed class LongAlternative(Fixture data) : IRouteSource
    {
        public async Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            var primary = (await data.RoutesAsync(input, ct))[0];
            var slow = primary.Sections[0] with { Duration = TimeSpan.FromDays(8), Spans = [] };
            return [primary, new([slow], false, [])];
        }
    }

    [Fact]
    public async Task LongAlternativeDoesNotAbortPrimary()
    {
        var data = new Fixture(clock);
        using var cache = new ForecastCache(data, clock);
        var report = await Fixtures.Analysis(new LongAlternative(data), data, cache)
            .AnalyzeAsync(Input, Now, default);
        Assert.True(report.Routes[1].BeyondSevenDays);
        Assert.Equal(0, Assert.Single(report.Best).Route);
    }

    [Fact]
    public async Task ExhaustedQuotaIsVisible()
    {
        var data = new Fixture(clock);
        using var cache = new ForecastCache(data, clock);
        var report = await Fixtures.Analysis(data, data, cache, calls: 0).AnalyzeAsync(Input, Now, default);
        Assert.True(report.Diagnostics.BudgetExhausted);
        Assert.Equal("budget", report.Progress.Pause);
        Assert.Empty(report.Best);
        Assert.Equal(0, report.Diagnostics.ForecastCalls);
    }

    private sealed class RoutingSpy : IRouteSource
    {
        public int Calls;
        public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task SavedGeometryBypassesRouting()
    {
        var data = new SyntheticSource(clock);
        var spy = new RoutingSpy();
        using var cache = new ForecastCache(data, clock);
        var saved = (await data.RoutesAsync(Input, default))[1];
        var result = await Fixtures.Analysis(spy, data, cache)
            .AnalyzeAsync(Input with { Planned = Now.AddHours(10) }, Now, default, [saved]);
        Assert.Equal(0, spy.Calls);
        Assert.Same(saved, Assert.Single(result.Routes).Source);
        Assert.True(Assert.Single(result.Routes[0].Candidates).Comparable);
    }
}
