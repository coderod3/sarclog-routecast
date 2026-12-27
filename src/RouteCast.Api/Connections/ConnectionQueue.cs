using System.Threading.Channels;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;

namespace RouteCast.Api.Connections;

public sealed record ConnectionJob(Guid CompanyId, Guid? Offer = null, Guid? Delivery = null);

public sealed class ConnectionQueue
{
    private readonly Channel<ConnectionJob> jobs = Channel.CreateUnbounded<ConnectionJob>();
    public void Post(ConnectionJob job) => jobs.Writer.TryWrite(job);
    internal IAsyncEnumerable<ConnectionJob> ReadAsync(CancellationToken ct) => jobs.Reader.ReadAllAsync(ct);
}

public sealed class ConnectionWorker(ConnectionQueue queue, IServiceScopeFactory scopes, Dispatcher dispatcher,
    ILogger<ConnectionWorker> log) : BackgroundService
{
    private const int Attempts = 4;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Parallel.ForEachAsync(queue.ReadAsync(stoppingToken),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stoppingToken }, async (job, ct) =>
                {
                    try
                    {
                        if (job.Delivery is { } delivery) await dispatcher.Deliver(delivery, ct);
                        if (job.Offer is { } offer) await Refresh(job.CompanyId, offer, ct);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        log.LogError("Connection job failed ({Error}).\n{Trace}", e.GetType().Name, e.StackTrace);
                    }
                });
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task Refresh(Guid company, Guid offer, CancellationToken ct)
    {
        for (int i = 0; i < Attempts; i++)
        {
            if (i > 0) await Task.Delay(Pause * i, ct);
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<Tenant>().Id = company;
            await scope.ServiceProvider.GetRequiredService<ConnectionService>().Refresh(offer, ct);
            var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
            if (!await db.Set<CapacityOffer>().AnyAsync(o => o.CompanyId == company && o.Id == offer && o.Evidence == null &&
                o.Status == OfferStatus.Open, ct)) return;
        }
    }
}

public sealed class ConnectionReview(IServiceScopeFactory scopes, TimeProvider clock, OperationSettings settings)
{
    private static readonly TimeSpan Horizon = TimeSpan.FromDays(14);

    [AutomaticRetry(Attempts = 0)]
    public async Task Run(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (stale, until) = (now - settings.Interval, now + Horizon);
        await using var scope = scopes.CreateAsyncScope();
        var offers = await scope.ServiceProvider.GetRequiredService<RouteCastDbContext>().Set<CapacityOffer>().AsNoTracking()
            .Where(o => o.Status != OfferStatus.Closed && o.Arrival > now)
            .Select(o => new { o.CompanyId, o.Id, o.PlanId, Due = o.Kind != OfferKind.Trip && o.Departure > now && o.Departure < until &&
                (o.Checked == null || o.Checked < stale) }).ToListAsync(ct);
        foreach (var offer in offers)
        {
            await using var inner = scopes.CreateAsyncScope();
            inner.ServiceProvider.GetRequiredService<Tenant>().Id = offer.CompanyId;
            var service = inner.ServiceProvider.GetRequiredService<ConnectionService>();
            if (offer.PlanId is { } plan) await service.Synchronize(plan, ct);
            if (offer.Due) await service.Refresh(offer.Id, ct);
        }
        await scope.ServiceProvider.GetRequiredService<ConnectionService>().Review(ct);
    }
}
