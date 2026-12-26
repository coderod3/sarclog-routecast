using System.Collections.Concurrent;

namespace RouteCast.Api.Weather;

public sealed class ForecastCache : IDisposable
{
    private sealed record Entry(ForecastWindow Window, DateTimeOffset At, int Size);
    private static readonly TimeSpan EmptyTtl = TimeSpan.FromMinutes(2);
    private readonly Lock sync = new();
    private readonly Dictionary<ForecastPoint, Entry> entries = [];
    private readonly Queue<(ForecastPoint Point, Entry Entry)> order = new();
    private readonly Dictionary<ForecastPoint, Task<ForecastWindow>> pending = [];
    private readonly CancellationTokenSource shutdown = new();
    private readonly IHourlyProvider provider;
    private readonly IForecastStore? store;
    private readonly TimeProvider clock;
    private readonly TimeSpan ttl, retention;
    private readonly SemaphoreSlim slots;
    private readonly int capacity, maxKeys;
    private int used;
    private long hits, misses, calls, cost;

    public string Provider => provider.Name;
    public long QueryCost => Interlocked.Read(ref cost);
    public (long Hits, long Misses, long Calls) Counters =>
        (Interlocked.Read(ref hits), Interlocked.Read(ref misses), Interlocked.Read(ref calls));

    public ForecastCache(IHourlyProvider provider, TimeProvider clock, int capacity = 131072, TimeSpan? ttl = null,
        TimeSpan? staleRetention = null, int concurrency = 4, int maxKeys = 200000, IForecastStore? store = null)
    {
        this.provider = provider;
        this.clock = clock;
        this.store = store;
        this.ttl = ttl ?? TimeSpan.FromHours(1);
        var stale = staleRetention ?? TimeSpan.FromHours(1);
        if (capacity <= 0 || concurrency <= 0 || maxKeys <= 0 || this.ttl <= TimeSpan.Zero || stale < TimeSpan.Zero ||
            this.ttl > TimeSpan.FromHours(6) || stale > TimeSpan.FromHours(6) - this.ttl)
            throw new ArgumentOutOfRangeException(nameof(staleRetention));
        retention = this.ttl + stale;
        this.capacity = capacity;
        this.maxKeys = maxKeys;
        slots = new(concurrency);
    }

    public async Task<IReadOnlyDictionary<ForecastKey, ForecastResult>> ReadAsync(IEnumerable<ForecastKey> requested,
        CancellationToken token = default, int maxCalls = int.MaxValue, ForecastMeter? meter = null, bool allowPartial = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCalls);
        meter ??= new();
        var groups = Validate(requested, token);
        var result = new Dictionary<ForecastKey, ForecastResult>();
        var stored = new Dictionary<ForecastPoint, Entry>();
        try { stored = await HydrateAsync(groups.Select(g => g.Key).ToArray(), token); }
        catch (OperationCanceledException) when (allowPartial && token.IsCancellationRequested) { }

        var reads = new List<(IGrouping<ForecastPoint, ForecastKey> Keys, Task<ForecastWindow> Task, Entry? Old)>();
        var owned = new List<(ForecastPoint Point, TaskCompletionSource<ForecastWindow> Source)>();
        lock (sync)
        {
            shutdown.Token.ThrowIfCancellationRequested();
            foreach (var group in groups)
            {
                var old = entries.GetValueOrDefault(group.Key) ?? stored.GetValueOrDefault(group.Key);
                if (old != null && Fresh(old))
                {
                    Interlocked.Add(ref hits, group.Count());
                    Interlocked.Add(ref meter.Hits, group.Count());
                    Collect(group, old.Window, null);
                    continue;
                }
                Interlocked.Add(ref misses, group.Count());
                Interlocked.Add(ref meter.Misses, group.Count());
                if (!pending.TryGetValue(group.Key, out var flight))
                {
                    if (owned.Count >= maxCalls)
                    {
                        Collect(group, ForecastWindow.Failed(ForecastError.Budget), old);
                        continue;
                    }
                    var source = new TaskCompletionSource<ForecastWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
                    owned.Add((group.Key, source));
                    pending[group.Key] = flight = source.Task;
                }
                reads.Add((group, flight, old));
            }
        }
        foreach (var batch in owned.Chunk(Math.Max(1, provider.BatchSize))) _ = LoadAsync(batch, meter, token);
        foreach (var (keys, task, old) in reads)
        {
            ForecastWindow window;
            try { window = await task.WaitAsync(token); }
            catch (OperationCanceledException) when (allowPartial && token.IsCancellationRequested)
            {
                window = ForecastWindow.Failed(ForecastError.Timeout);
            }
            Collect(keys, window, old);
        }
        return result;

        void Collect(IEnumerable<ForecastKey> keys, ForecastWindow window, Entry? old)
        {
            foreach (var key in keys)
                if (window.Error != ForecastError.None)
                {
                    var last = old != null && Age(old, retention) ? old.Window.Hours.GetValueOrDefault(key.HourUtc) : null;
                    result[key] = new(last == null ? ForecastStatus.Failure : ForecastStatus.Stale, last,
                        window.Error, window.RetryAfterUtc);
                }
                else if (window.Hours.TryGetValue(key.HourUtc, out var hour)) result[key] = new(ForecastStatus.Fresh, hour);
                else result[key] = new(key.HourUtc >= window.HorizonExclusiveUtc ? ForecastStatus.BeyondHorizon : ForecastStatus.Missing);
        }
    }

    private IGrouping<ForecastPoint, ForecastKey>[] Validate(IEnumerable<ForecastKey> requested, CancellationToken token)
    {
        var keys = new HashSet<ForecastKey>();
        int count = 0;
        foreach (var k in requested)
        {
            token.ThrowIfCancellationRequested();
            if (++count > maxKeys || k.HourUtc.Offset != TimeSpan.Zero || k.HourUtc.Ticks % TimeSpan.TicksPerHour != 0 ||
                k.Point.Latitude is < -90 or > 90 || k.Point.Longitude is < -180 or > 180 ||
                k.Point.SizeDegrees is <= 0 or > 180) throw new ArgumentException("Invalid forecast request.");
            keys.Add(k);
        }
        return keys.GroupBy(k => k.Point).ToArray();
    }

    private bool Age(Entry entry, TimeSpan limit)
    {
        var age = clock.GetUtcNow() - entry.At;
        return age >= TimeSpan.Zero && age < limit;
    }

    private bool Fresh(Entry entry) => Age(entry, entry.Window.Hours.Count == 0 && ttl > EmptyTtl ? EmptyTtl : ttl);

    private async Task<Dictionary<ForecastPoint, Entry>> HydrateAsync(IReadOnlyCollection<ForecastPoint> points, CancellationToken ct)
    {
        var found = new Dictionary<ForecastPoint, Entry>();
        if (store == null) return found;
        ForecastPoint[] absent;
        lock (sync)
        {
            foreach (var point in points) if (entries.TryGetValue(point, out var entry) && Fresh(entry)) found[point] = entry;
            absent = points.Where(p => !found.ContainsKey(p) && !pending.ContainsKey(p)).ToArray();
        }
        if (absent.Length == 0) return found;
        IReadOnlyList<(ForecastPoint Point, ForecastWindow Window, DateTimeOffset At)> rows;
        try { rows = await store.LoadAsync(Provider, absent, clock.GetUtcNow() - retention, ct); }
        catch (System.Data.Common.DbException) { return found; }
        lock (sync)
            foreach (var row in rows)
                if (!entries.TryGetValue(row.Point, out var current) || current.At < row.At)
                    found[row.Point] = Remember(row.Point, row.Window, row.At);
        return found;
    }

    private async Task LoadAsync((ForecastPoint Point, TaskCompletionSource<ForecastWindow> Source)[] batch, ForecastMeter meter,
        CancellationToken waiting)
    {
        var points = batch.Select(b => b.Point).ToArray();
        try
        {
            using (var queue = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token, waiting))
                try { await slots.WaitAsync(queue.Token); }
                catch (OperationCanceledException) when (!shutdown.IsCancellationRequested)
                {
                    lock (sync) foreach (var point in points) Forget(point);
                    foreach (var item in batch) item.Source.TrySetResult(ForecastWindow.Failed(ForecastError.Timeout));
                    return;
                }
            ForecastWindow[] windows;
            try
            {
                Interlocked.Add(ref calls, points.Length);
                Interlocked.Add(ref meter.Calls, points.Length);
                windows = await FetchAsync(points, meter);
                var failed = Enumerable.Range(0, points.Length)
                    .Where(i => windows[i].Error is ForecastError.Transport or ForecastError.Unavailable).ToArray();
                if (failed.Length > 0)
                {
                    var retry = await FetchAsync(failed.Select(i => points[i]).ToArray(), meter);
                    for (int i = 0; i < failed.Length; i++) windows[failed[i]] = retry[i];
                }
            }
            finally { slots.Release(); }
            windows = await StoreAsync(points, windows, meter);
            for (int i = 0; i < batch.Length; i++) batch[i].Source.TrySetResult(windows[i]);
        }
        catch (OperationCanceledException)
        {
            foreach (var item in batch) item.Source.TrySetCanceled();
        }
        catch (Exception)
        {
            foreach (var item in batch) item.Source.TrySetResult(ForecastWindow.Failed(ForecastError.Unavailable));
        }
        finally { lock (sync) foreach (var point in points) Forget(point); }

        void Forget(ForecastPoint point)
        {
            if (pending.TryGetValue(point, out var flight) && batch.Any(b => b.Source.Task == flight)) pending.Remove(point);
        }
    }

    private async Task<ForecastWindow[]> FetchAsync(ForecastPoint[] points, ForecastMeter meter)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var windows = await provider.FetchManyAsync(points, deadline.Token, meter).WaitAsync(deadline.Token);
            return windows.Length == points.Length ? windows
                : points.Select(_ => ForecastWindow.Failed(ForecastError.InvalidPayload)).ToArray();
        }
        catch (OperationCanceledException) when (!shutdown.IsCancellationRequested)
        {
            return points.Select(_ => ForecastWindow.Failed(ForecastError.Timeout)).ToArray();
        }
    }

    private async Task<ForecastWindow[]> StoreAsync(ForecastPoint[] points, ForecastWindow[] windows, ForecastMeter meter)
    {
        var accepted = new List<(int Index, ForecastWindow Window, DateTimeOffset At)>();
        for (int i = 0; i < windows.Length; i++)
        {
            if (windows[i].QueryCost is >= 0 and int value)
            {
                Interlocked.Add(ref meter.Cost, value);
                Interlocked.Increment(ref meter.KnownCosts);
                Interlocked.Add(ref cost, value);
            }
            if (windows[i].Error != ForecastError.None) continue;
            var (window, at) = Sanitize(windows[i]);
            windows[i] = window;
            if (window.Error == ForecastError.None) accepted.Add((i, window, at));
        }
        if (store != null && accepted.Any(a => a.Window.Hours.Count > 0))
        {
            var rows = accepted.Where(a => a.Window.Hours.Count > 0).ToArray();
            try
            {
                var saved = await store.SaveAsync(Provider, rows.Select(a => (points[a.Index], a.Window, a.At)).ToArray(), shutdown.Token);
                for (int i = 0; i < rows.Length; i++) windows[rows[i].Index] = saved[i];
            }
            catch (Exception e) when (e is System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException) { }
        }
        lock (sync) foreach (var (index, _, at) in accepted) Remember(points[index], windows[index], at);
        return windows;
    }

    private (ForecastWindow Window, DateTimeOffset At) Sanitize(ForecastWindow window)
    {
        var now = clock.GetUtcNow();
        var at = now;
        var hours = new Dictionary<DateTimeOffset, ForecastHour>();
        foreach (var (time, h) in window.Hours)
        {
            if (time != h.ValidUtc || time.Offset != TimeSpan.Zero || time.Ticks % TimeSpan.TicksPerHour != 0 ||
                time >= window.HorizonExclusiveUtc || h.Provider != Provider || h.RetrievedUtc > now ||
                now - h.RetrievedUtc >= ttl) continue;
            if (h.RetrievedUtc < at) at = h.RetrievedUtc;
            static decimal? AtLeast(decimal? value, decimal floor) => value < floor ? null : value;
            hours[time] = h with
            {
                WindKph = AtLeast(h.WindKph, 0),
                GustKph = AtLeast(h.GustKph, 0),
                VisibilityMeters = AtLeast(h.VisibilityMeters, 0),
                PrecipitationMmPerHour = AtLeast(h.PrecipitationMmPerHour, 0),
                TemperatureCelsius = AtLeast(h.TemperatureCelsius, -273.15m)
            };
        }
        return window.Hours.Count > 0 && hours.Count == 0 ? (ForecastWindow.Failed(ForecastError.InvalidPayload), at)
            : (window with { Hours = hours }, at);
    }

    private Entry Remember(ForecastPoint point, ForecastWindow window, DateTimeOffset at)
    {
        var entry = new Entry(window, at, Math.Max(1, window.Hours.Count));
        if (entries.Remove(point, out var previous)) used -= previous.Size;
        if (entry.Size > capacity) return entry;
        while (used > capacity - entry.Size && order.TryDequeue(out var oldest))
            if (entries.TryGetValue(oldest.Point, out var current) && ReferenceEquals(current, oldest.Entry))
            {
                entries.Remove(oldest.Point);
                used -= current.Size;
            }
        entries[point] = entry;
        order.Enqueue((point, entry));
        used += entry.Size;
        return entry;
    }

    public void Dispose()
    {
        shutdown.Cancel();
        lock (sync) { entries.Clear(); order.Clear(); used = 0; }
    }
}
