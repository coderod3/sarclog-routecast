using System.Text.Json;
using RouteCast.Demo;
using RouteCast.Api.Pavement;
using RouteCast.Api.Providers;
using RouteCast.Api.Analysis;
using RouteCast.Api.Fleet;
using RouteCast.Api.Planning;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class ProductTests
{
    private sealed class Routes(SyntheticSource fixture) : IRouteSource, IPavementProvider
    {
        public string Name => "Fixture";
        public async Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct) =>
            (await fixture.RoutesAsync(input, ct)).WithoutRoadDetails();
        public Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct) =>
            Task.FromResult(new PavementResult([], "HTTP 429", 1));
    }

    [Theory]
    [InlineData(true, 7)]
    [InlineData(false, 13)]
    public async Task CuritibaToAracajuSupportsLongRoutesWithBoundedForecasts(bool stops, int count)
    {
        var now = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(now);
        var source = new SyntheticSource(clock);
        var routes = new Routes(source);
        using var forecasts = new ForecastCache(source, clock);
        var engine = Fixtures.Analysis(routes, routes, forecasts, 1);
        var input = new AnalysisInput(new(-25.4284, -49.2733), new(-10.9472, -37.0731),
            new(350, 240, 900, 14000, 9500), new(VehicleBodyType.Closed, false),
            new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            now.AddDays(6), stops);
        var report = await engine.AnalyzeAsync(input, now, default);
        Assert.True(report.Routes[0].Meters > 2_000_000);
        Assert.Equal(count, report.Routes[0].Candidates.Length);
        Assert.True(report.Diagnostics.BudgetExhausted);
        Assert.Empty(report.Best);
        Assert.Equal(1, forecasts.Counters.Calls);
        var full = Fixtures.Analysis(routes, routes, forecasts);
        var complete = await full.AnalyzeAsync(input, now, default);
        Assert.NotEmpty(complete.Best);
        Assert.All(complete.Routes.Where(r => !r.Blocked), r =>
        {
            Assert.Equal(count, r.Candidates.Length);
            Assert.All(r.Candidates, c =>
            {
                Assert.True(c.WeatherComplete);
                Assert.NotNull(c.Risk.Index);
                Assert.All(c.Segments, s => Assert.NotEmpty(s.Factors));
                if (stops) Assert.NotEmpty(c.Stops);
            });
        });
    }

    [Theory]
    [InlineData(true, 7)]
    [InlineData(false, 13)]
    public async Task MapRestrictionPreservesWeatherAndOptions(bool stops, int count)
    {
        var now = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(now);
        var source = new SyntheticSource(clock);
        var routes = new Routes(source);
        using var forecasts = new ForecastCache(source, clock);
        var engine = Fixtures.Analysis(routes, routes, forecasts, 24);
        var report = await engine.AnalyzeAsync(new(new(0, 0), new(0, .02), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            now.AddDays(1), stops), now, default);
        Assert.Equal(3, report.Routes.Length);
        Assert.Equal("Fixture HTTP 429", report.Diagnostics.Pavement);
        Assert.NotEmpty(report.Best);
        Assert.All(report.Routes, route => Assert.Equal(count, route.Candidates.Length));
        Assert.All(report.Routes[0].Candidates, c =>
        {
            var option = OptionSummary.Describe(report, report.Routes[0], c, 0);
            Assert.Equal(100d, option.WeatherPercent);
            Assert.Equal(0d, option.RoadPercent);
            Assert.Equal(0d, option.AlertsPercent);
            Assert.NotNull(c.Risk.Index);
            Assert.Contains("pavimentação", option.Missing);
            Assert.Equal(report.Best.Any(b => b.Route == 0 && b.Shift == c.Shift), option.Recommended);
            Assert.Contains("IR ", OptionSummary.Summary(report, report.Routes[0], c));
            Assert.True(c.Comparable);
            Assert.False(c.ApprovalEvidence);
            Assert.NotNull(c.Segments[0].Factors[0]);
            Assert.NotNull(c.Segments[0].MeteorologicalPeak);
            Assert.NotNull(c.Segments[0].Forecasts[0].Hour);
        });
    }

    [Fact]
    public async Task RefreshFillsMissingWindowsWithoutRoutingOrLosingEvictedSamples()
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new TestClock(now);
        var source = new SyntheticSource(clock);
        var routes = new Routes(source);
        using var forecasts = new ForecastCache(source, clock, capacity: 360, store: new MemoryForecasts());
        var engine = Fixtures.Analysis(routes, routes, forecasts, 1);
        var input = new AnalysisInput(new(0, 0), new(0, 1), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            now.AddDays(1));
        var report = await engine.AnalyzeAsync(input, now, default);
        var initial = report.Routes[0];
        Assert.Empty(report.Best);
        for (int i = 1; i <= report.Diagnostics.Cells; ++i)
        {
            report = await engine.AnalyzeAsync(input, now, default, report.Saved());
            Assert.Equal(0, report.Diagnostics.RoutingHttp + report.Diagnostics.AttributesHttp);
            Assert.Equal(initial.Geometry[0], report.Routes[0].Geometry[0]);
        }
        Assert.Equal(report.Diagnostics.Cells, forecasts.Counters.Calls);
        Assert.NotEmpty(report.Best);
        Assert.Equal(0, report.Diagnostics.ForecastCalls);
    }

    [Fact]
    public void ProfileIsDerivedAndBoundToVehicle()
    {
        var vehicle = new Vehicle
        {
            CapacityKg = 1000,
            WidthCm = 200,
            LengthCm = 600,
            GrossKg = 3500,
            High = false,
            TareKg = 2000
        };
        var form = new PlanForm(new("A", 0, 0), new("B", 1, 1), vehicle.Id, Guid.NewGuid(), Guid.NewGuid(),
            999.2m, null, true, DateTimeOffset.UnixEpoch);
        Assert.Equal(3000, Planner.BuildDraft(form, vehicle)!.CurrentWeightKg);
        Assert.Null(Planner.BuildDraft(form with { LoadKg = 1001 }, vehicle));
        Assert.Null(Planner.BuildDraft(form with { VehicleId = Guid.NewGuid() }, vehicle));
        vehicle.High = null;
        Assert.Null(Planner.BuildDraft(form, vehicle));
    }

    [Fact]
    public void SearchRequiresPosition()
    {
        using var data = JsonDocument.Parse("""
            {"items":[{"title":"abc"},{"title":"invalid","position":{"lat":100,"lng":0}},
            {"title":"valid","position":{"lat":-15,"lng":-45}}]}
            """);
        Assert.Equal("valid", Assert.Single(Geocoder.Parse(data.RootElement)).Label);
    }

    [Fact]
    public void SearchDistinguishesIdenticalTitles()
    {
        using var data = JsonDocument.Parse("""
            {"items":[{"title":"Loja","address":{"label":"Rua A"},"position":{"lat":1,"lng":2}},
            {"title":"Loja","address":{"label":"Rua B"},"position":{"lat":1,"lng":3}}]}
            """);
        var places = Geocoder.Parse(data.RootElement);
        Assert.Equal("Loja · Rua A", places[0].Label);
        Assert.Equal("Loja · Rua B", places[1].Label);
    }
}
