using RouteCast.Api.Analysis;
using RouteCast.Api.Pavement;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Demo;

public sealed class SyntheticSource(TimeProvider clock) : IRouteSource, IPavementProvider, IHourlyProvider
{
    public string Name => "Synthetic";

    public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
    {
        var a = input.Origin with { ElevationMeters = 100 };
        var b = input.Destination with { ElevationMeters = 100 };
        return Task.FromResult(new[] { Make(0), Make(1), Make(2) });

        Itinerary Make(int i)
        {
            double length = RouteSegmenter.Distance(a, b);
            var mid = RouteSegmenter.Interpolate(a, b, length / 2);
            mid = mid with { Latitude = mid.Latitude + i * Math.Min(.005, length / 1000000), ElevationMeters = 100 };
            var meters = RouteSegmenter.Distance(a, mid) + RouteSegmenter.Distance(mid, b);
            var duration = TimeSpan.FromSeconds(Math.Max(1, meters / 16));
            return new([new([a, mid, b], meters, duration,
                [new(0, duration, $"demo{i}", i == 1 ? [] : ["dividedRoad"], meters)])],
                i == 2, i == 2 ? ["SyntheticCritical"] : []);
        }
    }

    public Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct) =>
        Task.FromResult(new PavementResult([], "Matched", 0)
        { Intervals = wanted.ToDictionary(r => r, _ => new PavementPiece[] { new(0, 1, true, false, Name) }) });

    public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var start = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerHour));
        var hours = Enumerable.Range(0, 360).Select(i => start.AddHours(i)).ToDictionary(t => t,
            t => new ForecastHour(t, now, Name, "UTC", t.Hour % 3 == 0 ? 12 : 3, 15, 21, 5000, 25));
        return Task.FromResult(new ForecastWindow(hours, start.AddHours(360)));
    }
}
