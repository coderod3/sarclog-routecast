using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Api.Notifications;
using RouteCast.Api.Weather;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Planning;

public sealed partial class Planner
{
    private Work? internalClaim;

    private Work Queue(PlannedRoute plan, WorkKind kind, DateTimeOffset due, string key) =>
        Add(new Work
        {
            PlanId = plan.Id,
            Approval = plan.Approved,
            Revision = plan.Version,
            Kind = kind,
            Due = due,
            Ready = due,
            Key = key
        });

    private Task CancelWork(PlannedRoute plan, CancellationToken ct)
    {
        var current = internalClaim?.Id ?? Guid.Empty;
        return Rows<Work>().Where(w => w.PlanId == plan.Id && w.Id != current &&
            (w.State == WorkState.Pending || w.State == WorkState.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.State, w =>
                w.Kind == WorkKind.Delivery && w.State == WorkState.Running && w.Attempted != null
                    ? WorkState.Uncertain : WorkState.Cancelled), ct);
    }

    private Task<Company> LockCalculation(CancellationToken ct) => internalClaim == null
        ? db.LockCompany(tenant, ct) : LockInternal(ct);

    private async Task<Company> LockInternal(CancellationToken ct)
    {
        var claim = internalClaim ?? throw new UnauthorizedAccessException();
        var company = await db.Companies.FromSqlInterpolated(
            $"""SELECT * FROM "Companies" WHERE "Id" = {claim.CompanyId} FOR UPDATE""").SingleAsync(ct);
        if (!company.Active || !await Rows<Work>().AnyAsync(w => w.Id == claim.Id && w.PlanId == claim.PlanId &&
            w.State == WorkState.Running && w.Lease == claim.Lease && w.Ready > Now, ct))
            throw new UnauthorizedAccessException();
        return company;
    }

    private void Record(PlannedRoute p, string action, bool system = false) =>
        Add(new PlanEvent
        {
            PlanId = p.Id,
            Actor = system ? Guid.Empty : tenant.UserId,
            SystemActor = system,
            Action = action,
            At = Now,
            Version = p.Version,
            OptionId = p.Approved
        });

    private static bool Scheduled(PlannedRoute plan) => plan.Status is PlanStatus.Scheduled or PlanStatus.Alert;

    internal async Task ExecuteWork(Work claim, CancellationToken ct)
    {
        if (tenant.Id != Guid.Empty || claim.Lease == null) throw new UnauthorizedAccessException();
        internalClaim = claim;
        tenant.Id = claim.CompanyId;
        AnalysisInput? input = null;
        Itinerary[]? geometry = null;
        Notification? notification = null;
        long version;
        if (claim.PlanId is not { } planId)
        {
            await InformCompany(claim, ct);
            return;
        }
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockInternal(ct);
            var plan = await Rows<PlannedRoute>().SingleAsync(p => p.Id == planId, ct);
            var job = await Rows<Work>().SingleAsync(w => w.Id == claim.Id, ct);
            version = plan.Version;
            if (plan.Approved != job.Approval || plan.Status == PlanStatus.Cancelled && job.Message != "TripCancelled")
                job.State = WorkState.Cancelled;
            else if (job.Kind == WorkKind.Forecast)
            {
                if (version != job.Revision || plan.Intent != "AwaitForecast") job.State = WorkState.Cancelled;
            }
            else if (job.Kind == WorkKind.Delivery)
                notification = await PrepareDelivery(plan, job, ct);
            else if (!Scheduled(plan)) job.State = WorkState.Cancelled;
            else if (job.Kind == WorkKind.Late)
            {
                await Managers(plan, "LateStart", ct);
                Record(plan, "LateStart", true);
                job.State = WorkState.Done;
            }
            else if (plan.Departure <= Now)
            {
                plan.Intent = null;
                plan.Due = null;
                job.State = WorkState.Cancelled;
            }
            else
            {
                var approved = (await Approved(plan, ct))!;
                var snapshot = Read<Snapshot>(approved.Analysis.Snapshot);
                input = snapshot.Input with { WindowHours = 0, Planned = snapshot.Input.WithStops ? approved.Option.Arrival : approved.Option.Departure };
                geometry = [Read<Itinerary>(approved.Alternative.Geometry)];
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            if (job.State != WorkState.Running) return;
        }
        db.ChangeTracker.Clear();
        if (claim.Kind == WorkKind.Forecast)
        {
            var result = await Calculate(planId, new(version, claim.Id), null, false, ct);
            db.ChangeTracker.Clear();
            await using var reconcile = await db.Database.BeginTransactionAsync(ct);
            await LockInternal(ct);
            var status = (result as IStatusCodeHttpResult)?.StatusCode;
            var row = await Rows<Work>().SingleOrDefaultAsync(w => w.Id == claim.Id && w.State == WorkState.Running &&
                w.Lease == claim.Lease, ct);
            if (row != null)
            {
                if (status is >= 400) Dispatcher.Retry(row, Now, "ForecastDeferred");
                else row.State = WorkState.Done;
                await db.SaveChangesAsync(ct);
            }
            await reconcile.CommitAsync(ct);
            return;
        }
        if (notification != null)
        {
            await Deliver(claim, notification, ct);
            return;
        }
        AnalysisReport? report = null;
        try { report = await engine.Run(input!, geometry, ct); }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or TimeoutException or InvalidOperationException ||
            e is OperationCanceledException && !ct.IsCancellationRequested)
        { }
        await using var finish = await db.Database.BeginTransactionAsync(ct);
        await LockInternal(ct);
        var current = await Rows<PlannedRoute>().SingleAsync(p => p.Id == planId, ct);
        var work = await Rows<Work>().SingleAsync(w => w.Id == claim.Id, ct);
        if (current.Approved != claim.Approval || !Scheduled(current) || current.Departure <= Now)
            work.State = WorkState.Cancelled;
        else if (current.Version != version)
            Dispatcher.Retry(work, Now, "VersionChanged");
        else
        {
            var approved = (await Approved(current, ct))!;
            var route = report?.Routes.SingleOrDefault();
            var candidate = route?.Candidates.SingleOrDefault();
            if (report == null || route == null || candidate?.ApprovalEvidence != true || candidate.Risk.Index == null ||
                !SameInstant(candidate.Departure, approved.Option.Departure) || !SameInstant(candidate.Arrival, approved.Option.Arrival) ||
                Json(route.Source) != approved.Alternative.Geometry)
            {
                current.Stale = true;
                Record(current, "ForecastUnavailable", true);
                Dispatcher.Retry(work, Now, "ForecastUnavailable");
            }
            else
            {
                var baseline = approved.Option;
                var previous = await Warnings(baseline, ct);
                var warnings = candidate.Segments.SelectMany((s, i) => s.Forecasts.Select(f => Warning(i, f)))
                    .OfType<Bulletin>();
                var reason = Operations.Alert(baseline.Level!.Value, baseline.RiskIndex!.Value,
                    candidate.Risk.Maximum!.Value, candidate.Risk.Index.Value, previous, warnings);
                current.Version++;
                var (analysis, options) = archive.Write(current.Id, current.Version, Now, approved.Analysis.Snapshot, report);
                var option = options.Single();
                current.Latest = analysis.Id;
                current.Level = option.Level;
                current.Stale = false;
                bool changed = (reason != null) != (current.Status == PlanStatus.Alert);
                current.AlertReason = reason;
                current.Status = reason == null ? PlanStatus.Scheduled : PlanStatus.Alert;
                Record(current, reason ?? "Reevaluated", true);
                if (changed) await Managers(current, reason ?? "Recovered", ct);
                work.State = WorkState.Done;
                await archive.SaveAsync(ct);
                await Regenerate(current, option, ct);
            }
            current.Due = await Rows<Work>().Where(w => w.PlanId == current.Id && w.Kind == WorkKind.Monitor &&
                w.Id != work.Id && w.State == WorkState.Pending).MinAsync(w => (DateTimeOffset?)w.Ready, ct);
            if (work.State == WorkState.Pending && (current.Due == null || current.Due > work.Ready)) current.Due = work.Ready;
            current.Intent = current.Due.HasValue ? "MonitorPending" : null;
        }
        await db.SaveChangesAsync(ct);
        await finish.CommitAsync(ct);
        await connections.Synchronize(planId, ct);
    }

    private static bool SameInstant(DateTimeOffset a, DateTimeOffset b) => (a - b).Duration().Ticks < 10;

    private static Bulletin? Warning(int ordinal, ForecastResult forecast) =>
        forecast.Notice is { } n ? new(n.Id, ordinal, n.Color, n.From, n.Until) : null;

    private async Task<Bulletin[]> Warnings(OptionRecord option, CancellationToken ct)
    {
        var rows = await (from a in Rows<SegmentAssessment>()
                          join s in Rows<RouteSegment>() on a.SegmentId equals s.Id
                          join f in Rows<ForecastEvidence>() on a.Id equals f.AssessmentId
                          where a.OptionId == option.Id
                          select new { s.Ordinal, f.Observation }).ToListAsync(ct);
        return rows.Select(x => Warning(x.Ordinal, Read<ArchivedWeather>(x.Observation).Forecast)).OfType<Bulletin>().ToArray();
    }
}
