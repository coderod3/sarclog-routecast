using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Planning;

public sealed partial class Planner
{
    private IQueryable<AnalysisOperation> Live(DateTimeOffset now) =>
        Rows<AnalysisOperation>().Where(x => x.State == "Pending" && x.Expires > now);

    public async Task<IResult> Calculate(Guid id, Calculation input, Reschedule? move, bool refresh, CancellationToken ct)
    {
        if (input.Key == Guid.Empty) return Results.BadRequest();
        string request = move != null ? Json(move) : refresh ? "refresh" + Json(input) : Json(input);
        var lease = Guid.NewGuid();
        Snapshot snapshot;
        string? geometry = null;
        Itinerary[]? saved = null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var company = await LockCalculation(ct);
            var plan = await Rows<PlannedRoute>().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (plan == null) return Results.NotFound();
            var now = Now;
            await Rows<AnalysisOperation>().Where(x => x.State == "Pending" && x.Expires <= now)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Reserved, false).SetProperty(x => x.State, "Expired"), ct);
            var op = await Rows<AnalysisOperation>().SingleOrDefaultAsync(x => x.PlanId == id && x.Key == input.Key, ct);
            if (op != null)
            {
                if (op.Request != request) return Results.Conflict();
                if (op.Result.HasValue) return Results.Ok(new
                {
                    analysisId = op.Result,
                    version = await Rows<RiskAnalysis>().Where(x => x.Id == op.Result).Select(x => x.Version).SingleAsync(ct)
                });
                if (op.Version == plan.Version && op.State == "Deferred" && plan.Due > now) return Results.Accepted();
            }
            if (plan.Version != input.Version || (move == null ? !Editable(plan) : plan.Status is not (PlanStatus.Scheduled or PlanStatus.Alert))
                || await Live(now).AnyAsync(x => x.PlanId == id, ct)) return Results.Conflict();
            var draft = Read<Draft>(plan.Draft);
            if (move != null)
            {
                if (move.Target <= now || !move.Available || !move.Rested) return Results.BadRequest();
                draft = draft with { Target = move.Target.ToUniversalTime() };
                var approved = await Approved(plan, ct);
                if (approved == null) return Results.Conflict();
                geometry = approved.Alternative.Geometry;
                var length = approved.Option.Arrival - approved.Option.Departure;
                var leaving = draft.WithStops ? draft.Target - length : draft.Target;
                if (await Busy(plan, leaving, leaving + length, ct) is { } clash) return Refuse(clash);
            }
            if (refresh)
            {
                if (plan.Status != PlanStatus.Analyzed) return Results.Conflict();
                saved = (await Rows<RouteAlternative>().Where(x => x.AnalysisId == plan.Latest).OrderBy(x => x.Ordinal)
                    .Select(x => x.Geometry).ToListAsync(ct)).Select(Read<Itinerary>).ToArray();
            }
            var current = await Resolve(draft, company, ct);
            if (current == null) return Results.Conflict();
            snapshot = current;
            if (move != null)
            {
                var original = (await Approved(plan, ct))!.Analysis;
                var prior = Read<Snapshot>(original.Snapshot);
                if (Json(prior with { Draft = draft, Input = prior.Input with { Planned = draft.Target } }) != Json(snapshot))
                    return Results.Conflict();
            }
            bool reserve = !await Rows<MonthlyUsage>().AnyAsync(x => x.PlanId == id, ct);
            int month = PlanningPolicy.Month(now, zone);
            if (reserve)
            {
                int used = await Rows<MonthlyUsage>().CountAsync(x => x.Month == month, ct);
                int held = await Live(now).CountAsync(x => x.Month == month && x.Reserved, ct);
                if (!PlanningPolicy.CanReserve(company.Plan, used + held)) return Results.Conflict(new { error = "Quota" });
            }
            op ??= Add(new AnalysisOperation { PlanId = id, Key = input.Key, Version = input.Version, Request = request });
            op.State = "Pending";
            op.Lease = lease;
            op.Expires = now.AddMinutes(2);
            op.Month = month;
            op.Reserved = reserve;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
        AnalysisReport? report = null;
        try
        {
            report = geometry == null ? await engine.Run(snapshot.Input, saved, ct)
                : await engine.Run(snapshot.Input with { WindowHours = 0 }, [Read<Itinerary>(geometry)], ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or ArgumentException or
            OperationCanceledException or TimeoutException or InvalidOperationException)
        { }
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return await Finish(id, lease, snapshot, report, move, geometry, refresh, cleanup.Token);
    }

    private async Task<IResult> Finish(Guid id, Guid lease, Snapshot snapshot, AnalysisReport? report,
        Reschedule? move, string? geometry, bool refresh, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await LockCalculation(ct);
        var plan = await Rows<PlannedRoute>().SingleAsync(x => x.Id == id, ct);
        var op = await Live(Now).SingleOrDefaultAsync(x => x.PlanId == id && x.Lease == lease, ct);
        if (op == null || plan.Version != op.Version) return Results.Conflict();
        bool charge = op.Reserved;
        string? limit = null;
        op.Reserved = false;
        async Task<IResult> Failure(string code, int status)
        {
            op.State = code;
            plan.Failure = code;
            if (code == "Deferred")
            {
                plan.Intent = "AwaitForecast";
                plan.Due = plan.Target.AddDays(-14) > Now ? plan.Target.AddDays(-14) : Now.AddHours(1);
                Queue(plan, WorkKind.Forecast, plan.Due.Value, $"forecast/{plan.Version}/{plan.Due.Value.UtcTicks}");
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Json(new { error = code, plan.Due, requiredLocations = code == "WeatherBudget" ? report?.Diagnostics.Cells : null }, statusCode: status);
        }
        if (report == null || report.Routes.Length == 0) return await Failure("RoutingFailed", 502);
        if (Json(await Resolve(snapshot.Draft, company, ct)) != Json(snapshot)) return await Failure("AssignmentChanged", 409);
        var forecasts = report.Routes.SelectMany(r => r.Candidates)
            .SelectMany(c => c.Segments).SelectMany(s => s.Forecasts).ToArray();
        if (move == null && forecasts.Length > 0 && forecasts.All(x => x.Status == Weather.ForecastStatus.BeyondHorizon))
            return await Failure("Deferred", 202);
        if (move != null)
        {
            var r = report.Routes.Single();
            var candidate = r.Candidates.SingleOrDefault(c => c.Shift == TimeSpan.Zero);
            if (candidate == null || Json(r.Source) != geometry ||
                !PlanningPolicy.CanSchedule(company.Plan, candidate.ApprovalEvidence, r.Blocked, candidate.Risk.Maximum,
                    move.AcceptCritical, move.Available, move.Rested, candidate.Departure, Now))
                return await Failure("RescheduleRejected", 409);
            if (await Busy(plan, candidate.Departure, candidate.Arrival, ct) is { } clash)
            {
                op.State = clash.Kind;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Refuse(clash);
            }
        }
        if (report.Diagnostics.BudgetExhausted && forecasts.Length > 0 &&
            forecasts.All(f => f.Hour == null && f.Notice == null && f.Error == Weather.ForecastError.Budget))
            return await Failure("WeatherBudget", 429);
        if (charge)
        {
            int used = await Rows<MonthlyUsage>().CountAsync(x => x.Month == op.Month, ct);
            if (!PlanningPolicy.CanReserve(company.Plan, used)) return await Failure("Quota", 409);
            var terms = Plans.Find(company.Plan)!;
            Add(new MonthlyUsage { PlanId = id, Month = op.Month, Excess = terms.IsExcess(used) });
            limit = terms.Notice(used + 1);
        }
        if (refresh && !charge && !await Advanced(plan, report, ct))
        {
            op.State = "Completed";
            op.Result = plan.Latest;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { analysisId = plan.Latest, plan.Version });
        }
        await CancelWork(plan, ct);
        plan.Version++;
        var (analysis, options) = archive.Write(id, plan.Version, Now, Json(snapshot), report);
        op.State = "Completed";
        op.Result = plan.Latest = analysis.Id;
        plan.Failure = plan.Intent = null;
        plan.Due = null;
        plan.Status = PlanStatus.Analyzed;
        plan.Level = null;
        if (move != null)
        {
            var option = options.Single(x => x.Shift == TimeSpan.Zero);
            plan.Target = snapshot.Draft.Target;
            plan.Draft = Json(snapshot.Draft);
            Schedule(plan, option, new(move.Version, option.Id, move.Available, move.Rested, move.AcceptCritical), "Rescheduled");
            await archive.SaveAsync(ct);
            await Regenerate(plan, option, ct);
            if (plan.SharedStamp != null) Inform(plan, plan.DriverId, "TripRescheduled");
        }
        if (limit != null) await Managers(plan, limit, ct);
        await archive.SaveAsync(ct);
        await tx.CommitAsync(ct);
        Announce();
        if (charge) queue.Post(new(CompanyId, Settle: true));
        if (move != null) await connections.Synchronize(id, ct);
        return Results.Ok(new { analysisId = analysis.Id, plan.Version });
    }

    private async Task<bool> Advanced(PlannedRoute plan, AnalysisReport report, CancellationToken ct)
    {
        var last = await Rows<RiskAnalysis>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == plan.Latest, ct);
        if (last?.Report == null || last.Created <= Now.AddHours(-1)) return true;
        var stored = Read<ArchivedReport>(last.Report);
        return stored.Progress == null || report.Progress.Loaded > stored.Progress.Loaded ||
            report.Diagnostics.UnrequestedReferences < stored.Diagnostics.UnrequestedReferences ||
            report.Diagnostics.AlertsComplete == true && stored.Diagnostics.AlertsComplete != true;
    }
}
