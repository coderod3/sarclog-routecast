using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Notifications;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Planning;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record NoticeRules([property: JsonRequired] int LeadMinutes);

public sealed partial class Planner
{
    private readonly List<Guid> urgent = [];

    private void Announce()
    {
        foreach (var id in urgent) queue.Post(new(CompanyId, Delivery: id));
        urgent.Clear();
    }

    private Work Inform(PlannedRoute plan, Guid recipient, string message, string? reference = null)
    {
        var delivery = Queue(plan, WorkKind.Delivery, Now, $"event/{reference ?? plan.Version.ToString()}/{message}/{recipient}");
        delivery.Recipient = recipient;
        delivery.Message = message;
        if (internalClaim == null) urgent.Add(delivery.Id);
        return delivery;
    }

    internal async Task<IResult> Notices(NoticeRules input, CancellationToken ct)
    {
        if (input.LeadMinutes is < 10 or > 180) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        company.LeadMinutes = input.LeadMinutes;
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE "Work" SET "Due" = "Entry" - make_interval(mins => {input.LeadMinutes}), "Ready" = "Entry" - make_interval(mins => {input.LeadMinutes})
            WHERE "CompanyId" = {company.Id} AND "State" = 0 AND "Attempt" = 0 AND "Entry" IS NOT NULL AND "Due" > {Now}
            """, ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private async Task<Work[]> Managers(PlannedRoute plan, string message, CancellationToken ct, string? reference = null)
    {
        var ids = await db.Memberships.Where(m => m.CompanyId == CompanyId && m.Active && m.Confirmed &&
            m.User.Role == UserRole.Manager).Select(m => m.UserId).ToListAsync(ct);
        return [.. ids.Select(recipient => Inform(plan, recipient, message, reference))];
    }

    private async Task Regenerate(PlannedRoute plan, OptionRecord option, CancellationToken ct)
    {
        if (plan.SharedStamp == null) return;
        if (!await db.Memberships.AnyAsync(m => m.CompanyId == CompanyId && m.UserId == plan.DriverId &&
            m.Active && m.Confirmed && m.Stamp == plan.SharedStamp, ct)) return;
        var lead = TimeSpan.FromMinutes(await db.Companies.Where(c => c.Id == CompanyId).Select(c => c.LeadMinutes).SingleAsync(ct));
        var previous = await Rows<Work>().Where(w => w.PlanId == plan.Id && w.Approval == plan.Approved &&
            w.Segment != null).ToListAsync(ct);
        foreach (var old in previous.Where(w => w.State is WorkState.Pending or WorkState.Running))
            old.State = old.State == WorkState.Running && old.Attempted != null ? WorkState.Uncertain : WorkState.Cancelled;
        var rows = await (from a in Rows<SegmentAssessment>()
                          join s in Rows<RouteSegment>() on a.SegmentId equals s.Id
                          where a.OptionId == option.Id
                          orderby s.Ordinal
                          select new { a.Id, a.Level, s.Ordinal, s.Driving, s.Points }).ToListAsync(ct);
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
            var worst = Worst(evidence[row.Id].Select(x => x.Weather), row.Level);
            var points = Read<Position[]>(row.Points);
            var item = Queue(plan, WorkKind.Delivery, entry - lead,
                $"segment/{plan.Approved}/{plan.Version}/{row.Ordinal}/{plan.SharedStamp}");
            item.Recipient = plan.DriverId;
            item.Segment = row.Ordinal;
            item.Level = row.Level;
            item.Entry = entry;
            item.RelevantUntil = cursor;
            item.Place = Routing.Localities.Between(points[0], points[^1]);
            item.Condition = DrivingAdvice.Condition(worst?.Factors, worst?.Forecast.Conditions() ?? new(null, null, null, null));
            item.Message = DrivingAdvice.Recommend(row.Level, worst?.Factors);
            item.Forecast = Json(worst?.Forecast.Hour);
        }
    }

    private static DateTimeOffset? Retrieved(string? forecast)
    {
        if (forecast == null) return null;
        using var document = JsonDocument.Parse(forecast);
        var hour = document.RootElement is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().FirstOrDefault() : document.RootElement;
        return hour.ValueKind == JsonValueKind.Object ? hour.GetProperty("RetrievedUtc").GetDateTimeOffset() : null;
    }

    private string Clock(DateTimeOffset at, string format = "dd/MM 'às' HH:mm") => TimeZoneInfo.ConvertTime(at, zone).ToString(format);

    private Notification Compose(PlannedRoute plan, Work job, string driver)
    {
        var route = Describe(plan);
        var page = $"#/avisos/{job.Id}";
        var departure = plan.Started ?? plan.Departure;
        if (job.Segment == null)
        {
            var (title, text) = Messages.Describe(job.Message!);
            var facts = new List<(string, string)> { ("Viagem", route) };
            if (job.Entry is { } happened) facts.Add(("Enviado", Clock(happened)));
            if (job.Place != null) facts.Add(("Perto de", job.Place));
            if (job.Condition != null) facts.Add(("Mensagem", job.Condition));
            if (departure is { } leaving) facts.Add(("Saída", Clock(leaving)));
            if (job.Recipient != plan.DriverId) facts.Add(("Motorista", driver));
            var action = job.Message!.StartsWith("Usage", StringComparison.Ordinal) ? "Ver meu plano" : job.Recipient == plan.DriverId ? "Ver roteiro" : "Ver viagem";
            return new(job.Id, job.Recipient!.Value, title, text, page, action, [.. facts]);
        }
        var place = job.Place ?? $"trecho {job.Segment + 1}";
        var entry = job.Entry ?? job.Due;
        var warning = new List<(string, string)> { ("Trecho", place), ("Passagem", Clock(entry)), ("Viagem", route) };
        if (Retrieved(job.Forecast) is { } retrieved) warning.Add(("Previsão de", Clock(retrieved)));
        return new(job.Id, job.Recipient!.Value, $"{Messages.Risk(job.Level)} às {Clock(entry, "HH:mm")}: {place}",
            job.Condition == null ? job.Message! : $"{job.Condition}. {job.Message}", page, "Ver no roteiro", [.. warning], job.RelevantUntil);
    }

    private async Task<Notification?> PrepareDelivery(PlannedRoute plan, Work job, CancellationToken ct)
    {
        var member = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.CompanyId == CompanyId &&
            m.UserId == job.Recipient && m.Active && m.Confirmed, ct);
        if (member == null || (job.Segment != null
            ? !DriverAccess(plan, member) || plan.Status is PlanStatus.Completed or PlanStatus.Cancelled || job.RelevantUntil <= Now
            : Messages.Driver.Contains(job.Message) ? !DriverAccess(plan, member) : member.User.Role != UserRole.Manager))
        {
            job.State = WorkState.Cancelled;
            return null;
        }
        job.Attempted = Now;
        var driver = await db.Users.Where(u => u.Id == plan.DriverId).Select(u => u.Name).SingleAsync(ct);
        return Compose(plan, job, driver);
    }

    private async Task InformCompany(Work claim, CancellationToken ct)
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
                var (title, text) = Messages.Describe(job.Message!);
                notification = new(job.Id, member.UserId, title, text, $"#/avisos/{job.Id}",
                    job.OpportunityId == null ? "Ver meu plano" : "Ver oportunidade", await Route(job.OpportunityId, ct));
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
        if (notification != null) await Deliver(claim, notification, ct);
    }

    private async Task<(string, string)[]> Route(Guid? opportunity, CancellationToken ct)
    {
        var demand = await (from o in db.Set<Connections.Opportunity>()
                            join d in db.Set<Connections.TransportDemand>() on o.DemandId equals d.Id
                            where o.Id == opportunity
                            select new { d.OriginLabel, d.DestinationLabel, o.PickupAt }).SingleOrDefaultAsync(ct);
        return demand == null ? [] : [("Carga", Connections.ConnectionService.Locality(demand.OriginLabel) + " → " +
            Connections.ConnectionService.Locality(demand.DestinationLabel)), ("Coleta", Clock(demand.PickupAt))];
    }

    private async Task Deliver(Work claim, Notification notification, CancellationToken ct)
    {
        var result = await transport.Push(notification, ct);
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
                w.Entry,
                w.Place,
                w.Condition,
                w.Level,
                retrieved = Retrieved(w.Forecast),
                w.Error,
                delay = w.Accepted - w.Due,
                from = draft?.Origin.Label ?? (x.From == null ? null : Connections.ConnectionService.Locality(x.From)),
                to = draft?.Destination.Label ?? (x.To == null ? null : Connections.ConnectionService.Locality(x.To))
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
