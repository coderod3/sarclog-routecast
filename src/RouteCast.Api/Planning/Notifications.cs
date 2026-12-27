using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Planning;

public record Notification(Guid Key, Guid Recipient, Guid? Subscription, string Message, string Link, string? Forecast);
public enum Acceptance { Unavailable, Accepted, Uncertain }

public interface INotificationTransport
{
    Task<Acceptance> Push(Notification item, CancellationToken ct);
    Task<Acceptance> Email(Notification item, CancellationToken ct);
}

internal sealed class OfflineTransport : INotificationTransport
{
    public Task<Acceptance> Push(Notification item, CancellationToken ct) => Task.FromResult(Acceptance.Unavailable);
    public Task<Acceptance> Email(Notification item, CancellationToken ct) => Task.FromResult(Acceptance.Unavailable);
}

public sealed partial class Planner
{
    private async Task Managers(PlannedRoute plan, string message, CancellationToken ct)
    {
        var ids = await db.Memberships.Where(m => m.CompanyId == CompanyId && m.Active && m.Confirmed &&
            m.User.Role == UserRole.Manager).Select(m => m.UserId).ToListAsync(ct);
        foreach (var recipient in ids)
        {
            var delivery = Queue(plan, WorkKind.Delivery, Now, $"event/{plan.Version}/{message}/{recipient}");
            delivery.Recipient = recipient;
            delivery.Message = message;
        }
    }

    private async Task Regenerate(PlannedRoute plan, OptionRecord option, CancellationToken ct)
    {
        if (plan.SharedStamp == null) return;
        if (!await db.Memberships.AnyAsync(m => m.CompanyId == CompanyId && m.UserId == plan.DriverId &&
            m.Active && m.Confirmed && m.Stamp == plan.SharedStamp, ct)) return;
        var previous = await Rows<Work>().Where(w => w.PlanId == plan.Id && w.Approval == plan.Approved &&
            w.Segment != null).ToListAsync(ct);
        foreach (var old in previous.Where(w => w.State is WorkState.Pending or WorkState.Running))
            old.State = old.State == WorkState.Running && old.Attempted != null ? WorkState.Uncertain : WorkState.Cancelled;
        var rows = await (from a in Rows<SegmentAssessment>()
                          join s in Rows<RouteSegment>() on a.SegmentId equals s.Id
                          where a.OptionId == option.Id
                          orderby s.Ordinal
                          select new { a.Id, a.Level, s.Ordinal, s.Driving }).ToListAsync(ct);
        var stops = await Rows<PlannedStop>().Where(x => x.OptionId == option.Id).ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToArray();
        var evidence = await archive.ReadAsync(ids, ct);
        var cursor = option.Departure;
        foreach (var row in rows)
        {
            var entry = cursor;
            cursor += row.Driving + TimeSpan.FromTicks(stops.Where(s => s.Segment == row.Ordinal).Sum(s => (s.End - s.Start).Ticks));
            if (!Operations.Notify(row.Level) || previous.Any(w => w.Segment == row.Ordinal && w.Recipient == plan.DriverId &&
                w.State is WorkState.Done or WorkState.Uncertain)) continue;
            var item = Queue(plan, WorkKind.Delivery, entry - settings.Lead,
                $"segment/{plan.Approved}/{plan.Version}/{row.Ordinal}/{plan.SharedStamp}");
            item.Recipient = plan.DriverId;
            item.Segment = row.Ordinal;
            item.RelevantUntil = cursor;
            item.Message = row.Level == RiskLevel.Critical
                ? "Risco crítico. Reavalie a viagem com o gestor antes do trecho."
                : "Risco alto. Confira as condições do trecho antes de seguir.";
            item.Forecast = Json(evidence[row.Id].Select(x => x.Weather.Forecast.Hour));
        }
    }

    private async Task<Notification?> PrepareDelivery(PlannedRoute plan, Work job, CancellationToken ct)
    {
        var member = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.CompanyId == CompanyId &&
            m.UserId == job.Recipient && m.Active && m.Confirmed, ct);
        if (member == null || (job.Segment != null
            ? !DriverAccess(plan, member) || plan.Status == PlanStatus.Completed || job.RelevantUntil <= Now
            : member.User.Role != UserRole.Manager))
        {
            job.State = WorkState.Cancelled;
            return null;
        }
        job.Attempted = Now;
        return new(job.Id, member.UserId, member.PushSubscription, job.Message!,
            job.Segment == null ? $"/api/registry/plans/{plan.Id}" : $"/api/registry/trips/{plan.Id}", job.Forecast);
    }

    private async Task Inform(Work claim, CancellationToken ct)
    {
        Notification? notification = null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockInternal(ct);
            var job = await Rows<Work>().SingleAsync(w => w.Id == claim.Id, ct);
            var member = await db.Memberships.SingleOrDefaultAsync(m => m.CompanyId == CompanyId && m.UserId == job.Recipient &&
                m.Active && m.Confirmed && m.User.Role == UserRole.Manager, ct);
            if (member == null) job.State = WorkState.Cancelled;
            else
            {
                job.Attempted = Now;
                notification = new(job.Id, member.UserId, member.PushSubscription, job.Message!,
                    $"/api/registry/connections/{job.OpportunityId}", null);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
        if (notification != null) await Deliver(claim, notification, ct);
    }

    private async Task Deliver(Work claim, Notification notification, CancellationToken ct)
    {
        var result = notification.Subscription == null ? Acceptance.Unavailable : await transport.Push(notification, ct);
        string channel = "Push";
        if (result == Acceptance.Unavailable)
        {
            channel = "Email";
            result = await transport.Email(notification, ct);
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockInternal(ct);
        var job = await Rows<Work>().SingleAsync(w => w.Id == claim.Id, ct);
        job.Channel = channel;
        if (result == Acceptance.Accepted)
        {
            job.Accepted = Now;
            job.State = WorkState.Done;
            job.Error = null;
        }
        else if (result == Acceptance.Uncertain)
        {
            job.State = WorkState.Uncertain;
            job.Error = "AcceptanceUnknown";
        }
        else Dispatcher.Retry(job, Now, "NoTransport");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    internal async Task<IResult> Subscription(bool consent, CancellationToken ct)
    {
        Guid? subscription = consent ? Guid.NewGuid() : null;
        await db.Memberships.Where(m => m.CompanyId == CompanyId && m.UserId == tenant.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.PushSubscription, subscription), ct);
        return Results.Ok(new { simulation = true, enabled = consent });
    }

    private IQueryable<Work> InboxRows() => Rows<Work>().Where(w => w.Kind == WorkKind.Delivery &&
        w.Recipient == tenant.UserId && (w.Segment == null ||
            db.Set<PlannedRoute>().Any(p => p.CompanyId == w.CompanyId && p.Id == w.PlanId &&
                p.SharedStamp == tenant.Stamp && p.DriverId == w.Recipient && p.Approved == w.Approval &&
                p.Status != PlanStatus.Cancelled)) && w.State != WorkState.Cancelled && w.Due <= Now);

    internal async Task<IResult> Inbox(CancellationToken ct)
    {
        var rows = await (from w in InboxRows()
                          join p in Rows<PlannedRoute>() on w.PlanId equals (Guid?)p.Id into plans
                          from p in plans.DefaultIfEmpty()
                          join o in db.Set<Connections.Opportunity>() on w.OpportunityId equals (Guid?)o.Id into opportunities
                          from o in opportunities.DefaultIfEmpty()
                          join d in db.Set<Connections.TransportDemand>() on o.DemandId equals d.Id into demands
                          from d in demands.DefaultIfEmpty()
                          orderby w.Due descending
                          select new
                          {
                              Item = w,
                              Draft = p == null ? null : p.Draft,
                              From = d == null ? null : d.OriginLabel,
                              To = d == null ? null : d.DestinationLabel
                          }).Take(100).ToListAsync(ct);
        return Results.Ok(rows.Select(x =>
        {
            var (w, draft) = (x.Item, x.Draft == null ? null : Read<Draft>(x.Draft));
            return new
            {
                w.Id,
                w.PlanId,
                w.OpportunityId,
                w.Message,
                w.Due,
                w.Attempted,
                w.Accepted,
                w.Channel,
                w.State,
                w.ReadAt,
                w.Segment,
                w.Forecast,
                w.Error,
                delay = w.Accepted - w.Due,
                from = draft?.Origin.Label ?? Connections.ConnectionService.Locality(x.From!),
                to = draft?.Destination.Label ?? Connections.ConnectionService.Locality(x.To!)
            };
        }));
    }

    internal async Task<IResult> MarkRead(Guid id, CancellationToken ct)
    {
        var at = Now;
        return await InboxRows().Where(w => w.Id == id).ExecuteUpdateAsync(s =>
            s.SetProperty(w => w.ReadAt, w => w.ReadAt ?? at), ct) == 1 ? Results.NoContent() : Results.NotFound();
    }
}
