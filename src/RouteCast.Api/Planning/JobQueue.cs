using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Connections;
using RouteCast.Api.Data;
using RouteCast.Domain.Connections;

namespace RouteCast.Api.Planning;

public sealed record Job(Guid CompanyId, Guid? Offer = null, Guid? Delivery = null, bool Settle = false);

public sealed class JobQueue
{
    private readonly Channel<Job> jobs = Channel.CreateUnbounded<Job>();
    public void Post(Job job) => jobs.Writer.TryWrite(job);
    internal IAsyncEnumerable<Job> ReadAsync(CancellationToken ct) => jobs.Reader.ReadAllAsync(ct);
}

public sealed class JobWorker(JobQueue queue, IServiceScopeFactory scopes, Dispatcher dispatcher,
    ILogger<JobWorker> log) : BackgroundService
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
                        if (job.Settle) await Settle(job.CompanyId, ct);
                        if (job.Offer is { } offer) await Refresh(job.CompanyId, offer, ct);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    {
                        log.LogError("Job failed ({Error}).\n{Trace}", e.GetType().Name, e.StackTrace);
                    }
                });
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task Settle(Guid company, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Billing.SubscriptionService>().Settle(company, ct);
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
