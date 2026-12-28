using RouteCast.Api.Analysis;
using RouteCast.Api.Pavement;
using RouteCast.Api.Providers;
using RouteCast.Api.Weather;
using RouteCast.Demo;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Tests;

internal static class Fixtures
{
    public static AnalysisService Analysis(IRouteSource routes, IPavementProvider? pavement, ForecastCache cache,
        int calls = int.MaxValue, int seconds = 60) => new(routes,
        new PavementSource(pavement == null ? [] : [pavement], null, new(TimeProvider.System)),
        new ForecastCollector(cache), new(calls, seconds));

    public static PavementResult Surface(IEnumerable<string> references, bool? paved, string status = "Fixture") =>
        new([], status, 0)
        {
            Intervals = paved is { } value
            ? references.ToDictionary(r => r, _ => new PavementPiece[] { new(0, 1, value, false, "fixture") }) : []
        };

    public static Itinerary[] WithoutRoadDetails(this Itinerary[] routes) => [.. routes.Select(r => r with
    { Sections = [.. r.Sections.Select(s => s with { Spans = [.. s.Spans.Select(x => x with { Attributes = null })] })] })];

    public static Itinerary[] Saved(this AnalysisReport report) => report.Routes.Select(r => r.Source!).ToArray();
}

internal sealed class MemoryForecasts : IForecastStore
{
    public readonly List<ForecastRecord> Rows = [];

    public Task<IReadOnlyList<(ForecastPoint Point, ForecastWindow Window, DateTimeOffset At)>> LoadAsync(string provider,
        IReadOnlyCollection<ForecastPoint> points, DateTimeOffset after, CancellationToken ct)
    {
        lock (Rows) return Task.FromResult<IReadOnlyList<(ForecastPoint, ForecastWindow, DateTimeOffset)>>(Rows
            .Where(r => r.Provider == provider && r.RetrievedUtc > after)
            .Select(r => (new ForecastPoint(r.Latitude, r.Longitude, r.SizeDegrees), r.ToWindow(), r.RetrievedUtc))
            .Where(r => points.Contains(r.Item1)).ToArray());
    }

    public Task<ForecastWindow[]> SaveAsync(string provider,
        IReadOnlyList<(ForecastPoint Point, ForecastWindow Window, DateTimeOffset At)> answers, CancellationToken ct)
    {
        var rows = answers.Select(a => ForecastRecord.From(provider, a.Point, a.Window, a.At)).ToArray();
        lock (Rows) Rows.AddRange(rows);
        return Task.FromResult(rows.Select(r => r.ToWindow()).ToArray());
    }
}

internal sealed class CountingQuota : IApiQuota
{
    public int Reserved, Confirmed;
    public DateTimeOffset ResetUtc => DateTimeOffset.UnixEpoch;
    public QuotaLimit Limit(ApiService service) => new(int.MaxValue, int.MaxValue);
    public Task<QuotaUsage> ReadAsync(ApiService service, CancellationToken ct) => Task.FromResult(new QuotaUsage(0, Reserved, Confirmed));
    public Task<bool> ReserveAsync(ApiService service, int records, CancellationToken ct)
    {
        Interlocked.Add(ref Reserved, records);
        return Task.FromResult(true);
    }
    public Task ConfirmAsync(ApiService service, DateTimeOffset reservedAt, int reserved, int actual, CancellationToken ct)
    {
        Interlocked.Add(ref Confirmed, reserved);
        return Task.CompletedTask;
    }
}

internal class SyntheticEngine(TimeProvider clock) : IAnalysisEngine
{
    public bool Ready => true;

    public virtual async Task<AnalysisReport> Run(AnalysisInput input, Itinerary[]? saved, CancellationToken ct)
    {
        var source = new SyntheticSource(clock);
        using var cache = new ForecastCache(source, clock);
        return await Fixtures.Analysis(source, source, cache).AnalyzeAsync(input, clock.GetUtcNow(), ct, saved);
    }
}
