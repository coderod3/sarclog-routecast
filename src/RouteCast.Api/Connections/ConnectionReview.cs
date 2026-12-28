using Hangfire;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;

namespace RouteCast.Api.Connections;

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
