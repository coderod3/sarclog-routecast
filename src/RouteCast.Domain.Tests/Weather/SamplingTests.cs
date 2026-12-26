using RouteCast.Domain.Weather;
using RouteCast.Api.Weather;
using RouteCast.Domain.Routing;
using Xunit;

namespace RouteCast.Domain.Tests.Weather;

public class SamplingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 31, 23, 0, 0, TimeSpan.FromHours(-3));
    private static TimeSpan H(int hours) => TimeSpan.FromHours(hours);
    private static DrivingSegment Segment(int hours, params Position[] points) =>
        new(0, [.. points], 0, H(hours), TimingSource.Summary, [], 0, DistanceSource.SummaryShare, true);

    private static ForecastKey Key(WeatherSample s) => new(
        new(s.Cell.Latitude, s.Cell.Longitude, s.Cell.SizeDegrees), s.HourUtc);

    [Fact]
    public void GridUsesFloorAndWrapsAntimeridian()
    {
        Assert.Equal(new WeatherCell(-.025m, -.075m, .05m), WeatherCell.At(new(-.05, -.051)));
        Assert.Equal(WeatherCell.At(new(0, 180)), WeatherCell.At(new(0, -180)));
        Assert.Equal(89.975m, WeatherCell.At(new(90, 0)).Latitude);
        Assert.Equal(-89.975m, WeatherCell.At(new(-90, 0)).Latitude);
        Assert.Equal(.15m, WeatherCell.At(new(.1, .1), .1m).Latitude);
        Assert.Throws<ArgumentOutOfRangeException>(() => WeatherCell.At(new(double.NaN, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => WeatherCell.At(new(0, 181)));
        Assert.Throws<ArgumentOutOfRangeException>(() => WeatherCell.At(new(0, 0), .07m));
    }

    [Fact]
    public void MidpointFollowsPathAndCrossesDateLine()
    {
        var sampling = new RouteSampling([Segment(1, new(0, 179.975), new(0, -179.975)),
            Segment(1, new(0, 0), new(.1, 0), new(.1, .1))]);
        Assert.Equal(180, Math.Abs(sampling.Midpoint(0).Longitude), 6);
        Assert.Equal(.1, sampling.Midpoint(1).Latitude, 6);
        var samples = sampling.Samples(DepartureCandidates.From(
            DrivingSchedule.WithoutStops(Start, [H(1)]), Start, 0).Single()).ToArray();
        Assert.Equal(2, samples.Length);
        Assert.Equal(179.975m, samples[0].Cell.Longitude);
        Assert.Equal(-179.975m, samples[1].Cell.Longitude);
        Assert.Equal(H(1).Ticks, samples.Sum(s => s.DrivingDuration.Ticks));
    }

    [Fact]
    public void HalfOpenHoursAndPartialCoverage()
    {
        var sampling = new RouteSampling([Segment(2, new(.01, .01), new(.01, .02))]);
        var samples = sampling.Samples(DepartureCandidates.From(
            DrivingSchedule.WithoutStops(Start.AddMinutes(30), [H(2)]), Start, 0).Single()).ToArray();
        Assert.Equal(new[] { 30d, 60d, 30d }, samples.Select(s => s.DrivingDuration.TotalMinutes));
        Assert.Equal(Start.ToUniversalTime(), samples[0].HourUtc);
        Assert.All(samples, s => Assert.Equal(TimeSpan.Zero, s.HourUtc.Offset));
        var coverage = WeatherCoverage.Measure(samples, s =>
            (s == samples[1], false, s == samples[2]));
        Assert.Equal(H(2), coverage.Total);
        Assert.Equal(H(1), coverage.Available);
        Assert.Equal(TimeSpan.Zero, coverage.Complete);
        Assert.True(coverage.BeyondHorizon);
    }

    [Fact]
    public void ConfigurableCandidatesExcludePastFromSampling()
    {
        var schedule = DrivingSchedule.WithoutStops(Start, [H(1)]);
        var options = DepartureCandidates.From(schedule, Start, 5, 2).ToArray();
        Assert.Equal(new[] { -4d, -2, 0, 2, 4 }, options.Select(o => o.Shift.TotalHours));
        Assert.False(options[1].Feasible);
        Assert.True(options[2].Feasible);
        Assert.Empty(new RouteSampling([]).Samples(options[0]));
        Assert.Equal(2027, options[^1].Departure.Year);
        Assert.Equal(Start.Offset, options[^1].Arrival.Offset);
        Assert.Throws<ArgumentOutOfRangeException>(() => DepartureCandidates.From(schedule, Start, 5, 0).ToArray());
    }

    [Fact]
    public void StopsAreShiftedButNeverSampled()
    {
        var plan = DrivingSchedule.WithStops(Start.AddHours(24), Start, [H(12)]);
        var candidates = DepartureCandidates.From(plan, Start.AddDays(-1)).ToArray();
        var sampling = new RouteSampling([Segment(12, new(.01, .01), new(.01, .02))]);
        Assert.Equal(7, candidates.Length);
        foreach (var option in candidates)
        {
            Assert.True(option.Arrival <= plan.DesiredArrival);
            var samples = sampling.Samples(option).ToArray();
            Assert.Equal(H(12).Ticks, samples.Sum(s => s.DrivingDuration.Ticks));
            foreach (var stop in option.Events.Where(e => e.Activity != JourneyActivity.Driving))
                Assert.DoesNotContain(samples, s => s.StartUtc < stop.End && s.StartUtc + s.DrivingDuration > stop.Start);
            Assert.Equal(option.Arrival, option.Events[^1].End);
        }
    }

    [Fact]
    public async Task AllDeparturesAndAlternativesShareTwoTimelineRequests()
    {
        var reference = Start.AddHours(-6);
        var options = DepartureCandidates.From(DrivingSchedule.WithoutStops(Start, [H(1), H(1)]), reference).ToArray();
        Assert.Equal(13, options.Length);
        var stopped = DepartureCandidates.From(DrivingSchedule.WithStops(Start + H(2), reference, [H(1), H(1)]), reference);
        var sampling = new RouteSampling([Segment(1, new(.01, .01), new(.01, .02)),
            Segment(1, new(.01, .06), new(.01, .07))]);
        var samples = options.Concat(stopped).SelectMany(sampling.Samples).ToArray();
        Assert.Equal(40, samples.Length);
        var json = TimelineTests.Payload("America/Sao_Paulo",
            Enumerable.Range(0, 14).Select(i => reference.AddHours(i)).ToArray());
        var handler = new WeatherHandler((_, _) => Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) }));
        using var http = new HttpClient(handler);
        var clock = new TestClock(reference.ToUniversalTime());
        using var cache = new ForecastCache(new TimelineProvider(http, "dummy", clock), clock);
        var keys = samples.Select(Key).ToArray();
        var results = await cache.ReadAsync(keys.Concat(keys).Concat(keys));
        Assert.Equal(26, results.Count);
        Assert.All(results.Values, r => Assert.Equal(ForecastStatus.Fresh, r.Status));
        var coverage = WeatherCoverage.Measure(samples, s =>
        {
            var result = results[Key(s)];
            return (result.Hour != null, result.IsComplete, result.Status == ForecastStatus.BeyondHorizon);
        });
        Assert.Equal(H(40), coverage.Available);
        Assert.Equal(TimeSpan.Zero, coverage.Complete);
        await cache.ReadAsync(keys);
        Assert.Equal((26L, 26L, 2L), cache.Counters);
        Assert.Equal(2, handler.Calls);
    }
}
