using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using RouteCast.Domain.Weather;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Analysis;

public class DistributionTests(ITestOutputHelper log)
{
    [Theory]
    [InlineData(48, 12)]
    [InlineData(34, 26)]
    public async Task DistributeWindowsAndPreserveSharedHours(int budget, int remainder)
    {
        var now = DateTimeOffset.UnixEpoch;
        var clock = new TestClock(now);
        using var client = new HttpClient(new WeatherHandler((req, _) => Task.FromResult(CoverageTests.Multi(req))));
        using var cache = new ForecastCache(new TimelineProvider(client, "fixture", clock, 20), clock, capacity: 210000);
        var routes = new List<WeatherSample[]>();
        for (int route = 0; route < 3; route++)
        {
            int count = route == 0 ? 204 : 192;
            routes.Add(Enumerable.Range(0, count).Select(i =>
            {
                int cell = route == 0 ? i : route == 1 ? i + 192 : i + 373;
                var at = now.AddHours(8).AddMinutes(i * 11);
                return new WeatherSample(i * 51 / count, new(-25 + cell * .025m, -49, .025m),
                    at.AddTicks(-at.Ticks % TimeSpan.TicksPerHour), at, TimeSpan.FromMinutes(11), new Position(0, 0));
            }).ToArray());
        }
        var ordered = routes.SelectMany(ForecastCollector.Spread).Concat(routes.SelectMany(x => x));
        ForecastKey Key(WeatherSample s) => new(new(s.Cell.Latitude, s.Cell.Longitude, s.Cell.SizeDegrees), s.HourUtc);
        var keys = ordered.Select(Key).Distinct().ToArray();
        Assert.Equal(565, keys.DistinctBy(k => k.Point).Count());
        foreach (var limit in new[] { budget, remainder, 565 })
        {
            var result = await cache.ReadAsync(keys, default, limit);
            foreach (var (index, route) in routes.Index())
            {
                var valid = route.Where(s => result[Key(s)].Hour != null).ToArray();
                var segments = valid.Select(s => s.SegmentIndex).Distinct().ToArray();
                log.WriteLine($"limit={limit} calls={cache.Counters.Calls} route={index} segments={segments.Length} minutes={valid.Sum(s => s.DrivingDuration.TotalMinutes)}/{route.Length * 11}");
                if (index == 0)
                {
                    Assert.Contains(0, segments);
                    Assert.Contains(25, segments);
                    Assert.Contains(50, segments);
                    Assert.Equal(Math.Min(51, (int)cache.Counters.Calls), segments.Length);
                }
                if (limit == 565) Assert.Equal(route.Length, valid.Length);
            }
            if (limit == remainder) Assert.Equal(60, cache.Counters.Calls);
        }
        Assert.Equal(565, cache.Counters.Calls);
    }
}
