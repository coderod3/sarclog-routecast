using RouteCast.Api.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Weather;

public class CacheTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly ForecastKey Key = new(new(-1.025m, 1.025m, .05m), Now);
    private readonly TestClock clock = new(Now);

    private sealed class Provider(TestClock clock) : IHourlyProvider
    {
        public string Name => "Synthetic";
        public ForecastError Error;
        public TaskCompletionSource? Gate;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls, Active, Peak;
        public TaskCompletionSource? Waiting;

        public async Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            int active = Interlocked.Increment(ref Active);
            lock (Started) Peak = Math.Max(Peak, active);
            Started.TrySetResult();
            if (Gate != null) { Waiting?.TrySetResult(); await Gate.Task.WaitAsync(ct); }
            Interlocked.Decrement(ref Active);
            if (Error != ForecastError.None) return ForecastWindow.Failed(Error);
            return new(new Dictionary<DateTimeOffset, ForecastHour>
            {
                [Now] = new(Now, clock.Now, Name, "UTC", 0, 5, null, 2000, 0)
            }, Now.AddHours(2));
        }
    }

    [Fact]
    public async Task DeadlinePreservesCompletedCells()
    {
        var provider = new Provider(clock);
        using var cache = new ForecastCache(provider, clock, concurrency: 1);
        using var stop = new CancellationTokenSource();
        await cache.ReadAsync([Key]);
        provider.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var other = Key with { Point = new(2, 1, .05m) };
        var result = cache.ReadAsync([Key, other], stop.Token, allowPartial: true);
        await provider.Waiting!.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stop.Cancel();
        var rows = await result;
        provider.Gate.TrySetResult();
        Assert.Equal(ForecastStatus.Fresh, rows[Key].Status);
        Assert.Equal(ForecastError.Timeout, rows[other].Error);
    }

    [Fact]
    public async Task FreshStaleExpiryAndIsolation()
    {
        var provider = new Provider(clock);
        using var cache = new ForecastCache(provider, clock, staleRetention: TimeSpan.FromMinutes(15));
        var missing = Key with { HourUtc = Now.AddHours(1) };
        var beyond = Key with { HourUtc = Now.AddHours(2) };
        var first = await cache.ReadAsync([Key, Key, missing, beyond]);
        Assert.Equal(ForecastStatus.Missing, first[missing].Status);
        Assert.Equal(ForecastStatus.BeyondHorizon, first[beyond].Status);
        Assert.Equal((0L, 3L, 1L), cache.Counters);
        provider.Error = ForecastError.Transport;
        clock.Now = Now.AddHours(1).AddTicks(-1);
        Assert.Equal(ForecastStatus.Fresh, (await cache.ReadAsync([Key]))[Key].Status);
        Assert.Equal(1, provider.Calls);
        clock.Now = Now.AddHours(1);
        var other = Key with { Point = Key.Point with { Latitude = 1.025m } };
        var failed = await cache.ReadAsync([Key, other, missing]);
        Assert.Equal(ForecastStatus.Stale, failed[Key].Status);
        Assert.Equal(ForecastError.Transport, failed[Key].Error);
        Assert.False(failed[Key].IsComplete);
        Assert.Equal(Now, failed[Key].Hour!.RetrievedUtc);
        Assert.Equal(ForecastStatus.Failure, failed[other].Status);
        Assert.Equal(ForecastStatus.Failure, failed[missing].Status);
        clock.Now = Now.AddMinutes(75);
        Assert.Null((await cache.ReadAsync([Key]))[Key].Hour);
        provider.Error = ForecastError.None;
        Assert.Equal(clock.Now, (await cache.ReadAsync([Key]))[Key].Hour!.RetrievedUtc);
    }

    [Fact]
    public async Task ConsumerCancellationDoesNotAbortSharedWindow()
    {
        var provider = new Provider(clock) { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var cache = new ForecastCache(provider, clock);
        using var cancel = new CancellationTokenSource();
        var first = cache.ReadAsync([Key], cancel.Token);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second = cache.ReadAsync([Key]);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        provider.Gate.SetResult();
        Assert.Equal(ForecastStatus.Fresh, (await second)[Key].Status);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task CapacityAndConcurrencyBounded()
    {
        var provider = new Provider(clock) { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var cache = new ForecastCache(provider, clock, capacity: 2, concurrency: 2);
        var keys = Enumerable.Range(1, 8).Select(i => Key with { Point = Key.Point with { Latitude = i } }).ToArray();
        var task = cache.ReadAsync(keys);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        provider.Gate.SetResult();
        Assert.Equal(8, (await task).Count);
        Assert.InRange(provider.Peak, 1, 2);
        await cache.ReadAsync(keys);
        Assert.InRange(cache.Counters.Hits, 0, 2);
        Assert.InRange(provider.Calls, 14, 16);
    }

    [Fact]
    public async Task InvalidHourAndCapacityRejected()
    {
        var provider = new Provider(clock);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ForecastCache(provider, clock, capacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ForecastCache(provider, clock, staleRetention: TimeSpan.FromHours(5).Add(TimeSpan.FromTicks(1))));
        using var cache = new ForecastCache(provider, clock);
        await Assert.ThrowsAsync<ArgumentException>(() => cache.ReadAsync([Key with { HourUtc = Now.AddSeconds(1) }]));
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task NoStaleReuseAtSixHours()
    {
        var provider = new Provider(clock);
        using var cache = new ForecastCache(provider, clock, staleRetention: TimeSpan.FromHours(5));
        await cache.ReadAsync([Key]);
        provider.Error = ForecastError.Unavailable;
        clock.Now = Now.AddHours(6).AddTicks(-1);
        Assert.Equal(ForecastStatus.Stale, (await cache.ReadAsync([Key]))[Key].Status);
        clock.Now = Now.AddHours(6);
        Assert.Equal(ForecastStatus.Failure, (await cache.ReadAsync([Key]))[Key].Status);
    }
}
