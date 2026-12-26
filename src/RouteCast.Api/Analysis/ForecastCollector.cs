using RouteCast.Api.Weather;
using RouteCast.Domain.Weather;

namespace RouteCast.Api.Analysis;

internal sealed record WeatherEvidence(IReadOnlyDictionary<ForecastKey, ForecastResult> Forecasts, InmetSnapshot? Alerts);

public sealed class ForecastCollector(ForecastCache forecasts, ForecastCache? alternate = null, Inmet? inmet = null)
{
    private const double MainShare = .55;

    internal static ForecastKey Key(WeatherSample sample) => new(
        new(sample.Cell.Latitude, sample.Cell.Longitude, sample.Cell.SizeDegrees), sample.HourUtc);

    internal static ForecastKey[] Prioritize(IReadOnlyList<PreparedRoute> routes) => routes.GroupBy(r => r.Route.Blocked)
        .OrderBy(g => g.Key).SelectMany(g => Order([.. g])).Distinct().ToArray();

    private static List<ForecastKey> Order(PreparedRoute[] routes)
    {
        var options = routes.Select(r => r.Options.Where(o => o.Schedule.Feasible)
            .OrderBy(o => o.Schedule.Shift.Duration()).ToArray()).ToArray();
        var keys = new List<ForecastKey>();
        var spread = options.Select(o => Spread(o.FirstOrDefault()?.Samples ?? []).ToArray()).ToArray();
        for (int i = 0; i < spread.Max(x => x.Length); i++)
            keys.AddRange(spread.Where(s => i < s.Length).Select(s => Key(s[i])));
        keys.AddRange(options.SelectMany(o => o).SelectMany(o => o.Samples).Select(Key));
        return keys;
    }

    internal static IEnumerable<WeatherSample> Spread(IEnumerable<WeatherSample> samples)
    {
        var segments = samples.GroupBy(s => s.SegmentIndex)
            .Select(g => g.GroupBy(s => s.Cell).MaxBy(cell => cell.Sum(s => s.DrivingDuration.Ticks))!.First()).ToArray();
        if (segments.Length == 0) yield break;
        yield return segments[0];
        if (segments.Length == 1) yield break;
        yield return segments[^1];
        var gaps = new PriorityQueue<(int Left, int Right), int>();
        gaps.Enqueue((0, segments.Length - 1), 1 - segments.Length);
        while (gaps.TryDequeue(out var range, out _))
        {
            var (left, right) = range;
            if (right - left < 2) continue;
            int mid = (left + right) / 2;
            yield return segments[mid];
            gaps.Enqueue((left, mid), left - mid);
            gaps.Enqueue((mid, right), mid - right);
        }
    }

    internal async Task<WeatherEvidence> ReadAsync(ForecastKey[] keys, int maxCalls, ForecastMeter meter, CancellationToken deadline,
        TimeSpan? remaining = null)
    {
        if (keys.Length == 0) return new(new Dictionary<ForecastKey, ForecastResult>(), null);
        var alerts = inmet?.ReadAsync(deadline);
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        if (alternate != null && remaining is { } time) turn.CancelAfter(time * MainShare);
        var data = (await forecasts.ReadAsync(keys, turn.Token, maxCalls, meter, allowPartial: true)).ToDictionary();
        if (alternate != null)
        {
            await FillAsync(data, deadline);
            for (int pass = 0; pass < 2 && !deadline.IsCancellationRequested; pass++)
            {
                var late = data.Where(x => x.Value is { Status: ForecastStatus.Failure or ForecastStatus.Stale, Error: ForecastError.Timeout })
                    .Select(x => x.Key).ToArray();
                int left = maxCalls - Volatile.Read(ref meter.Calls);
                if (late.Length == 0 || left <= 0) break;
                foreach (var (key, answer) in await forecasts.ReadAsync(late, deadline, left, meter, allowPartial: true))
                    if (answer.Status == ForecastStatus.Fresh) data[key] = answer;
            }
        }
        InmetSnapshot? snapshot = null;
        if (alerts != null)
            try { snapshot = await alerts; }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        return new(data, snapshot);
    }

    private async Task FillAsync(Dictionary<ForecastKey, ForecastResult> data, CancellationToken deadline)
    {
        var gaps = data.Where(x => x.Value.Status is ForecastStatus.Missing or ForecastStatus.Failure or ForecastStatus.Stale ||
            x.Value is { Status: ForecastStatus.Fresh, Hour.EssentialComplete: false }).Select(x => x.Key).ToArray();
        if (gaps.Length == 0) return;
        var answers = await alternate!.ReadAsync(gaps, deadline, allowPartial: true);
        foreach (var key in gaps)
        {
            var current = data[key];
            var other = answers[key];
            if (other is { Status: ForecastStatus.Fresh, Hour: { HasWeather: true } hour })
            {
                var main = current.Status == ForecastStatus.Fresh ? current.Hour : null;
                current = new(ForecastStatus.Fresh, ForecastHour.Merge(main, hour));
            }
            data[key] = current.EssentialComplete ? current : current with
            {
                AlternateIssue = other.Error switch
                {
                    ForecastError.None => "MissingFields",
                    ForecastError.Budget => "Quota",
                    ForecastError.RateLimited => "RateLimited",
                    ForecastError.InvalidPayload => "InvalidPayload",
                    _ => "Transport"
                }
            };
        }
    }
}
