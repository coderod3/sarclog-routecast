using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;

namespace RouteCast.Api.Planning;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ShareTrip(long Version, Guid DriverId, string? Email = null, string? Phone = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record StartTrip(long Version, bool AcknowledgeAlert = false);

internal static class TripEndpoints
{
    public static void MapTrips(this RouteGroupBuilder root, RouteGroupBuilder managers)
    {
        managers.MapPost("/plans/{id:guid}/share", (Guid id, ShareTrip input, Planner p, CancellationToken ct) =>
            p.Share(id, input, ct));
        managers.MapPost("/plans/{id:guid}/acknowledge", (Guid id, long version, Planner p, CancellationToken ct) =>
            p.Acknowledge(id, version, ct));
        managers.MapGet("/history", (DateTimeOffset? from, DateTimeOffset? until, int? page, bool? csv,
            Planner p, CancellationToken ct) => p.Completed(from, until, page ?? 1, csv == true, ct));
        var members = root.MapGroup("").RequireAuthorization("Member").RequireRateLimiting("member");
        members.MapGet("/trips", (Planner p, CancellationToken ct) => p.Trips(ct));
        members.MapGet("/trips/{id:guid}", (Guid id, Planner p, CancellationToken ct) => p.Trip(id, ct));
        members.MapPost("/trips/{id:guid}/start", (Guid id, StartTrip input, Planner p, CancellationToken ct) =>
            p.Progress(id, input, ct));
        members.MapPost("/trips/{id:guid}/finish", (Guid id, Planner p, CancellationToken ct) => p.Progress(id, null, ct));
        members.MapGet("/inbox", (Planner p, CancellationToken ct) => p.Inbox(ct));
        members.MapPost("/inbox/{id:guid}/read", (Guid id, Planner p, CancellationToken ct) => p.MarkRead(id, ct));
        members.MapPut("/push-simulation", (bool consent, Planner p, CancellationToken ct) => p.Subscription(consent, ct));
    }
}

public sealed partial class Planner
{
    private static bool DriverAccess(PlannedRoute plan, Membership member) =>
        member.Active && member.Confirmed && member.Stamp == plan.SharedStamp &&
        member.UserId == plan.DriverId && plan.Status != PlanStatus.Cancelled;

    private async Task<OptionRecord> Current(PlannedRoute plan, CancellationToken ct)
    {
        var baseline = (await Approved(plan, ct))!;
        return plan.Latest == baseline.Analysis.Id ? baseline.Option :
            await ForPlan(plan.Id).Where(x => x.Analysis.Id == plan.Latest &&
                x.Alternative.Digest == baseline.Alternative.Digest).Select(x => x.Option).SingleAsync(ct);
    }

    internal async Task<bool> AssignInvitation(RouteInvite invite, CancellationToken ct)
    {
        var plan = await db.Set<PlannedRoute>().SingleOrDefaultAsync(p => p.CompanyId == invite.CompanyId &&
            p.Id == invite.PlanId && p.Approved == invite.Approval, ct);
        if (plan == null || !Scheduled(plan)) return false;
        var driver = await db.Memberships.SingleAsync(m => m.CompanyId == invite.CompanyId && m.UserId == invite.UserId, ct);
        tenant.Id = invite.CompanyId;
        tenant.UserId = invite.UserId;
        plan.DriverId = invite.UserId;
        plan.SharedStamp = driver.Stamp;
        plan.Draft = Json(Read<Draft>(plan.Draft) with { DriverId = invite.UserId });
        plan.Version++;
        Record(plan, "RouteInvitationAccepted");
        await Regenerate(plan, await Current(plan, ct), ct);
        return true;
    }

    internal async Task<IResult> Share(Guid id, ShareTrip input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        var plan = await Rows<PlannedRoute>().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null || plan.DriverId != input.DriverId) return Results.NotFound();
        if (!Scheduled(plan) || plan.Version != input.Version) return Results.Conflict();
        var driver = await db.Memberships.Include(m => m.User).SingleAsync(m =>
            m.UserId == input.DriverId && m.CompanyId == CompanyId, ct);
        if (!driver.Active || !driver.Confirmed || (driver.User.Role != UserRole.Driver &&
            company.Kind != AccountKind.Independent)) return Results.Conflict();
        if (input.Email != null && AccountService.Address(input.Email) != driver.User.Email) return Results.BadRequest();
        if (input.Phone != null && !System.Text.RegularExpressions.Regex.IsMatch(input.Phone, @"\A\+?[0-9]{8,15}\z"))
            return Results.BadRequest();
        if (plan.SharedStamp != driver.Stamp)
        {
            plan.SharedStamp = driver.Stamp;
            Record(plan, "Shared");
            await Regenerate(plan, await Current(plan, ct), ct);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { plan.Id, plan.Version, link = $"/api/registry/trips/{id}", smsSent = false });
    }

    internal async Task<IResult> Acknowledge(Guid id, long version, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockCompany(tenant, ct);
        var plan = await Rows<PlannedRoute>().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null) return Results.NotFound();
        if (version != plan.Version || plan.Status != PlanStatus.Alert) return Results.Conflict();
        if (!await Rows<PlanEvent>().AnyAsync(e => e.PlanId == id && e.Version == version &&
            e.Actor == tenant.UserId && e.Action == "AlertAcknowledged", ct)) Record(plan, "AlertAcknowledged");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private IQueryable<PlannedRoute> Assigned() => Rows<PlannedRoute>().Where(p =>
        p.DriverId == tenant.UserId && p.SharedStamp == tenant.Stamp && p.Status != PlanStatus.Cancelled);

    internal async Task<IResult> Trips(CancellationToken ct) => Results.Ok((await (from p in Assigned()
                                                                                   join o in Rows<OptionRecord>() on p.Approved equals o.Id
                                                                                   join v in db.Vehicles on p.VehicleId equals v.Id
                                                                                   orderby p.Departure descending
                                                                                   select new { Plan = p, o.Arrival, v.Plate }).Take(100).ToListAsync(ct)).Select(x =>
                                                                                   {
                                                                                       var draft = Read<Draft>(x.Plan.Draft);
                                                                                       return new
                                                                                       {
                                                                                           x.Plan.Id,
                                                                                           x.Plan.Version,
                                                                                           x.Plan.Status,
                                                                                           x.Plan.Level,
                                                                                           x.Plan.AlertReason,
                                                                                           x.Plan.Departure,
                                                                                           x.Arrival,
                                                                                           x.Plan.Started,
                                                                                           x.Plan.Finished,
                                                                                           x.Plate,
                                                                                           from = draft.Origin.Label,
                                                                                           to = draft.Destination.Label
                                                                                       };
                                                                                   }));

    internal async Task<IResult> Trip(Guid id, CancellationToken ct)
    {
        var plan = await Assigned().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null) return Results.NotFound();
        return await Itinerary(id, (await Current(plan, ct)).Id, ct, plan);
    }

    internal async Task<IResult> Progress(Guid id, StartTrip? input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Companies.FromSqlInterpolated(
            $"""SELECT * FROM "Companies" WHERE "Id" = {CompanyId} FOR UPDATE""").SingleAsync(ct);
        var plan = await Assigned().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null || !await db.Memberships.AnyAsync(m => m.CompanyId == CompanyId && m.UserId == tenant.UserId &&
            m.Active && m.Company.Active && m.Stamp == tenant.Stamp, ct)) return Results.NotFound();
        var now = Now;
        if (input != null)
        {
            if (plan.Started.HasValue) return Results.Ok(new { plan.Started, plan.Version });
            if (!Scheduled(plan) || input.Version != plan.Version ||
                plan.Status == PlanStatus.Alert && !input.AcknowledgeAlert) return Results.Conflict();
            var option = await Current(plan, ct);
            if (now >= option.Arrival) return Results.Conflict();
            plan.Started = now;
            var delta = now - option.Departure;
            foreach (var job in await Rows<Work>().Where(w => w.PlanId == id &&
                (w.State == WorkState.Pending || w.State == WorkState.Running)).ToListAsync(ct))
            {
                if (job.Kind != WorkKind.Delivery) job.State = WorkState.Cancelled;
                else if (job.Segment != null)
                {
                    if (job.State == WorkState.Running && job.Attempted != null)
                    {
                        job.State = WorkState.Uncertain;
                        job.Error = "AcceptanceUnknown";
                        continue;
                    }
                    job.State = WorkState.Pending;
                    job.Lease = null;
                    job.Due += delta;
                    job.Ready = job.Due;
                    job.RelevantUntil += delta;
                }
            }
            Record(plan, plan.Status == PlanStatus.Alert ? "StartedWithAlertAcknowledged" : "Started");
            plan.Status = PlanStatus.InProgress;
            plan.Due = null;
            plan.Intent = null;
        }
        else
        {
            if (plan.Finished.HasValue) return Results.Ok(new { plan.Finished, plan.Version });
            if (plan.Status != PlanStatus.InProgress || now < plan.Started) return Results.Conflict();
            plan.Finished = now;
            plan.Status = PlanStatus.Completed;
            await CancelWork(plan, ct);
            Record(plan, "Completed");
            await Managers(plan, "Completed", ct);
        }
        plan.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await connections.Synchronize(id, ct);
        return Results.Ok(new
        {
            plan.Started,
            plan.Finished,
            plan.Version,
            delta = plan.Started - plan.Departure,
            duration = plan.Finished - plan.Started
        });
    }

    internal async Task<IResult> Completed(DateTimeOffset? from, DateTimeOffset? until, int page, bool csv, CancellationToken ct)
    {
        if (from >= until || page is < 1 or > 100000) return Results.BadRequest();
        var trips = Rows<PlannedRoute>().Where(p => p.Status == PlanStatus.Completed);
        if (from.HasValue) trips = trips.Where(p => p.Finished >= from.Value.ToUniversalTime());
        if (until.HasValue) trips = trips.Where(p => p.Finished < until.Value.ToUniversalTime());
        if (csv)
        {
            var all = await (from p in trips
                             join o in Rows<OptionRecord>() on p.Approved equals o.Id
                             orderby p.Finished descending, p.Id
                             select new { p.Id, p.Departure, o.Arrival, p.Started, p.Finished }).ToListAsync(ct);
            return Results.Text("id,departure,arrival,started,finished\r\n" + string.Join("\r\n",
                all.Select(x => $"{x.Id},{x.Departure:O},{x.Arrival:O},{x.Started:O},{x.Finished:O}")), "text/csv");
        }
        var rows = await (from p in trips
                          join o in Rows<OptionRecord>() on p.Approved equals o.Id
                          orderby p.Finished descending, p.Id
                          select new
                          {
                              p.Id,
                              p.Version,
                              p.Approved,
                              p.Latest,
                              p.Level,
                              p.Departure,
                              o.Arrival,
                              p.Started,
                              p.Finished,
                              o.RiskIndex,
                              p.Draft,
                              expected = o.Arrival - p.Departure,
                              actual = p.Finished - p.Started,
                              events = db.Set<PlanEvent>().Where(e => e.CompanyId == p.CompanyId && e.PlanId == p.Id)
                                  .OrderBy(e => e.At).Select(e => new { e.Action, e.Version, e.At }).ToArray()
                          })
            .Skip((page - 1) * 25).Take(25).ToListAsync(ct);
        return Results.Ok(rows.Select(r => new
        {
            r.Id,
            r.Version,
            r.Approved,
            r.Latest,
            r.Level,
            r.Departure,
            r.Arrival,
            r.Started,
            r.Finished,
            r.expected,
            r.actual,
            r.events,
            r.RiskIndex,
            draft = Read<Draft>(r.Draft)
        }));
    }
}
