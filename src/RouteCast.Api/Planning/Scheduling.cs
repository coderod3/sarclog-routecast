using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Api.Data;
using RouteCast.Api.Fleet;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Planning;

public sealed partial class Planner
{
    private class Selection
    {
        public required OptionRecord Option { get; init; }
        public required RouteAlternative Alternative { get; init; }
        public required RiskAnalysis Analysis { get; init; }
    }

    private IQueryable<Selection> ForPlan(Guid id) =>
        from analysis in Rows<RiskAnalysis>()
        join alt in Rows<RouteAlternative>() on analysis.Id equals alt.AnalysisId
        join option in Rows<OptionRecord>() on alt.Id equals option.AlternativeId
        where analysis.PlanId == id
        select new Selection { Option = option, Alternative = alt, Analysis = analysis };

    private Task<Selection?> Selected(PlannedRoute plan, Guid optionId, CancellationToken ct) =>
        ForPlan(plan.Id).SingleOrDefaultAsync(x => x.Option.Id == optionId && x.Analysis.Id == plan.Latest, ct);

    private Task<Selection?> Approved(PlannedRoute plan, CancellationToken ct) =>
        ForPlan(plan.Id).SingleOrDefaultAsync(x => x.Option.Id == plan.Approved, ct);

    private void Schedule(PlannedRoute plan, OptionRecord option, Decision decision, string action)
    {
        plan.Status = PlanStatus.Scheduled;
        plan.Departure = option.Departure;
        plan.Approved = option.Id;
        plan.Level = option.Level;
        plan.Intent = "MonitorPending";
        plan.AlertReason = null;
        plan.Stale = false;
        var checks = Operations.Checks(Now, option.Departure, settings.Interval).ToArray();
        plan.Due = checks.FirstOrDefault();
        foreach (var at in checks) Queue(plan, WorkKind.Monitor, at, $"monitor/{option.Id}/{at.UtcTicks}");
        Queue(plan, WorkKind.Late, option.Departure + settings.Tolerance, $"late/{option.Id}");
        Add(new PlanEvent
        {
            PlanId = plan.Id,
            Actor = tenant.UserId,
            Action = action,
            OptionId = option.Id,
            At = Now,
            Version = plan.Version,
            CriticalAccepted = decision.AcceptCritical,
            Rested = decision.Rested,
            Available = decision.Available
        });
    }

    public async Task<IResult> Decide(Guid id, long version, Decision? input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        var plan = await Rows<PlannedRoute>().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (plan == null) return Results.NotFound();
        if (input == null && plan.Status == PlanStatus.Cancelled) return Results.NoContent();
        if (version != plan.Version) return Results.Conflict();
        if (input == null)
        {
            if (!PlanningPolicy.CanCancel(plan.Status)) return Results.Conflict();
            plan.Version++;
            await CancelWork(plan, ct);
            plan.Status = PlanStatus.Cancelled;
            if (plan.SharedStamp != null) Inform(plan, plan.DriverId, "TripCancelled");
            plan.Intent = null;
            plan.Due = null;
            Add(new PlanEvent { PlanId = id, Actor = tenant.UserId, Version = plan.Version, At = Now, Action = "Cancelled" });
        }
        else
        {
            if (plan.Status != PlanStatus.Analyzed) return Results.Conflict();
            var selection = await Selected(plan, input.OptionId, ct);
            if (selection == null) return Results.NotFound();
            var option = selection.Option;
            var snapshot = Read<Snapshot>(selection.Analysis.Snapshot);
            if (selection.Analysis.Version != version || !PlanningPolicy.CanSchedule(company.Plan,
                option.Comparable, selection.Alternative.Blocked, option.Level, input.AcceptCritical,
                input.Available, input.Rested, option.Departure, Now) ||
                Json(await Resolve(snapshot.Draft, company, ct)) != Json(snapshot) || selection.Analysis.Created <= Now.AddHours(-1))
                return Results.Conflict();
            if (await Busy(plan, option.Departure, option.Arrival, ct) is { } clash) return Refuse(clash);
            plan.Version++;
            await CancelWork(plan, ct);
            Schedule(plan, option, input, "Approved");
        }
        await Rows<AnalysisOperation>().Where(x => x.PlanId == id && x.State == "Pending")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Reserved, false).SetProperty(x => x.State, "Superseded"), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Announce();
        if (input == null) await connections.Synchronize(id, ct);
        return input == null ? Results.NoContent() : Results.Ok(new { plan.Version, plan.Approved, plan.Departure });
    }

    public async Task<IResult> Usage(CancellationToken ct)
    {
        int month = PlanningPolicy.Month(Now, zone);
        var usage = Rows<MonthlyUsage>().Where(x => x.Month == month);
        return Results.Ok(new
        {
            month,
            used = await usage.CountAsync(ct),
            excess = await usage.CountAsync(x => x.Excess, ct),
            reserved = await Live(Now).CountAsync(x => x.Month == month && x.Reserved, ct)
        });
    }

    public async Task<IResult> List(int page, PlanStatus? status, RiskLevel? risk, DateOnly? day, CancellationToken ct)
    {
        if (page is < 1 or > 100000) return Results.BadRequest();
        var rows = Rows<PlannedRoute>();
        if (status.HasValue) rows = rows.Where(x => x.Status == status);
        if (risk.HasValue) rows = rows.Where(x => x.Level == risk);
        if (day.HasValue)
        {
            if (day.Value.Year is < 2 or > 9998) return Results.BadRequest();
            var local = day.Value.ToDateTime(TimeOnly.MinValue);
            DateTimeOffset start = TimeZoneInfo.ConvertTimeToUtc(local, zone);
            DateTimeOffset end = TimeZoneInfo.ConvertTimeToUtc(local.AddDays(1), zone);
            rows = rows.Where(x => (x.Departure ?? x.Target) >= start && (x.Departure ?? x.Target) < end);
        }
        return Results.Ok(await rows.OrderBy(x => x.Departure ?? x.Target).ThenBy(x => x.Id)
            .Skip((page - 1) * 25).Take(25).Select(x => new
            {
                x.Id,
                x.Version,
                x.Status,
                x.Target,
                x.Departure,
                x.Level,
                x.Latest,
                x.Approved,
                x.Intent,
                x.Due
            }).ToListAsync(ct));
    }

    public async Task<IResult> Detail(Guid id, CancellationToken ct)
    {
        var p = await Rows<PlannedRoute>().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p == null) return Results.NotFound();
        return Results.Ok(new
        {
            p.Id,
            p.Version,
            p.Status,
            p.Departure,
            p.Level,
            p.Approved,
            p.Latest,
            p.Failure,
            p.Due,
            p.Intent,
            p.AlertReason,
            p.Stale,
            p.Started,
            p.Finished,
            p.Opened,
            p.Target,
            shared = p.SharedStamp != null,
            draft = Read<Draft>(p.Draft),
            events = await Rows<PlanEvent>().Where(x => x.PlanId == id).OrderBy(x => x.Version)
                .Select(x => new { x.SystemActor, x.Action, x.Version, x.At, x.OptionId, x.CriticalAccepted, x.Rested, x.Available }).ToListAsync(ct)
        });
    }

    public async Task<IResult> History(Guid id, int page, CancellationToken ct)
    {
        if (page is < 1 or > 100000) return Results.BadRequest();
        if (!await Rows<PlannedRoute>().AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
        return Results.Ok(await Rows<RiskAnalysis>().Where(x => x.PlanId == id).OrderByDescending(x => x.Version)
            .Skip((page - 1) * 25).Take(25).Select(x => new { x.Id, x.Created, x.Version, x.Policy, x.Algorithm }).ToListAsync(ct));
    }

    public async Task<IResult> Options(Guid id, Guid analysisId, int page, CancellationToken ct)
    {
        if (page is < 1 or > 100000) return Results.BadRequest();
        var analysis = await Rows<RiskAnalysis>().SingleOrDefaultAsync(x => x.PlanId == id && x.Id == analysisId, ct);
        if (analysis == null) return Results.NotFound();
        var alternatives = await Rows<RouteAlternative>().Where(x => x.AnalysisId == analysisId).OrderBy(x => x.Ordinal)
            .Select(x => new { x.Id, x.Ordinal, x.Blocked, x.Digest, x.BeyondSevenDays }).ToListAsync(ct);
        var options = await ForPlan(id).Where(x => x.Analysis.Id == analysisId).OrderBy(x => x.Alternative.Ordinal)
            .ThenBy(x => x.Option.Departure).Skip((page - 1) * 40).Take(40).Select(x => x.Option).ToListAsync(ct);
        return Results.Ok(new
        {
            analysis.Created,
            analysis.Algorithm,
            analysis.Policy,
            alternatives,
            options,
            fresh = analysis.Created > Now.AddHours(-1)
        });
    }

    public async Task<IResult> Report(Guid id, Guid analysisId, CancellationToken ct)
    {
        var analysis = await Rows<RiskAnalysis>().AsNoTracking().SingleOrDefaultAsync(x => x.PlanId == id && x.Id == analysisId, ct);
        if (analysis == null) return Results.NotFound();
        var plan = await Rows<PlannedRoute>().AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var bookings = plan.Status == PlanStatus.Analyzed ? await db.BookingsAsync(CompanyId, Now, ct) : [];
        int units = await db.Vehicles.Where(v => v.CompanyId == CompanyId && v.Id == plan.VehicleId).Select(v => v.Units).SingleAsync(ct);
        var report = analysis.Report == null ? null : Read<ArchivedReport>(analysis.Report);
        var alternatives = await Rows<RouteAlternative>().AsNoTracking().Where(x => x.AnalysisId == analysisId)
            .OrderBy(x => x.Ordinal).ToListAsync(ct);
        var ids = alternatives.Select(x => x.Id).ToArray();
        var options = (await Rows<OptionRecord>().AsNoTracking().Where(x => ids.Contains(x.AlternativeId))
            .OrderBy(x => x.Departure).ToListAsync(ct)).ToLookup(x => x.AlternativeId);
        var driving = (await (from s in Rows<RouteSegment>()
                              join a in Rows<SegmentAssessment>() on s.Id equals a.SegmentId
                              where ids.Contains(s.AlternativeId)
                              select new { a.OptionId, a.Level, s.Driving }).ToListAsync(ct)).ToLookup(x => x.OptionId);
        long[] Exposure(Guid option) => [.. Enum.GetValues<RiskLevel>().Select(level =>
            driving[option].Where(x => x.Level == level).Sum(x => x.Driving.Ticks))];
        return Results.Ok(new
        {
            analysis.Id,
            analysis.Version,
            analysis.Created,
            analysis.Policy,
            analysis.Algorithm,
            expiresUtc = analysis.Created.AddHours(1),
            report?.Advisory,
            report?.Diagnostics,
            report?.Progress,
            routes = alternatives.Select(a =>
            {
                var totals = report?.Routes.SingleOrDefault(r => r.Route == a.Ordinal);
                var itinerary = Read<Itinerary>(a.Geometry);
                return new
                {
                    a.Id,
                    route = a.Ordinal,
                    a.Blocked,
                    a.BeyondSevenDays,
                    itinerary.Notices,
                    itinerary.Restrictions,
                    totals?.ContinuousWarning,
                    meters = totals?.Meters ?? itinerary.Sections.Sum(s => s.ProviderMeters),
                    driving = totals?.Driving ?? TimeSpan.FromTicks(itinerary.Sections.Sum(s => s.Duration.Ticks)),
                    bestShifts = totals?.BestShifts,
                    geometry = itinerary.Sections.Select(s => s.Geometry),
                    options = options[a.Id].Select(o => Merge(o, o.Metrics == null ? null : Read<OptionMetrics>(o.Metrics), Exposure(o.Id),
                        bookings.Clash(id, plan.VehicleId, units, plan.DriverId, new(o.Departure, o.Arrival))))
                };
            })
        });

        static object Merge(OptionRecord o, OptionMetrics? m, long[] exposure, Clash? clash) => new
        {
            clash,
            exposure,
            o.Id,
            o.AlternativeId,
            o.Departure,
            o.Arrival,
            o.Shift,
            o.Feasible,
            o.Recommended,
            o.RiskIndex,
            o.Level,
            o.BeyondHorizon,
            approvable = o.Comparable,
            comparable = m?.Comparable ?? o.Comparable,
            m?.Index,
            m?.DrivingTicks,
            m?.CoveredTicks,
            m?.FreshTicks,
            m?.CoveredMeters,
            m?.Missing,
            m?.Recoverable,
            m?.Issue,
            m?.RetryAfter,
            m?.WeatherPercent,
            m?.RoadPercent,
            m?.AlertsPercent,
            m?.MeteorologicalPeak
        };
    }

    public async Task<IResult> Describe(Guid id, Guid optionId, Providers.TravelSummary service, CancellationToken ct)
    {
        var item = await ForPlan(id).AsNoTracking().SingleOrDefaultAsync(x => x.Option.Id == optionId, ct);
        if (item == null) return Results.NotFound();
        var text = item.Option.Metrics == null ? null : await service.DescribeAsync(Read<OptionMetrics>(item.Option.Metrics),
            item.Alternative.Blocked, item.Option.Feasible, item.Option.RiskIndex, ct);
        return Results.Ok(new { text, generated = text != null });
    }

    private static ArchivedWeather? Worst(IEnumerable<ArchivedWeather> passage, RiskLevel? level)
    {
        var known = passage.Where(x => x.Factors != null).ToArray();
        return known.FirstOrDefault(x => x.Factors!.OverallLevel == level) ?? known.MaxBy(x => x.Factors!.OverallLevel);
    }

    private IQueryable<Work> SegmentAlerts(PlannedRoute plan) => Rows<Work>().Where(w => w.PlanId == plan.Id && w.Approval == plan.Approved &&
        w.Recipient == plan.DriverId && w.Segment != null && w.State != WorkState.Cancelled);

    private static object Show(Work w) => new
    {
        w.Id,
        w.Due,
        w.Entry,
        until = w.RelevantUntil,
        w.Segment,
        w.Place,
        w.Condition,
        w.Level,
        w.Message,
        w.ReadAt
    };

    public async Task<IResult> Itinerary(Guid id, Guid optionId, CancellationToken ct, PlannedRoute? active = null)
    {
        var item = await ForPlan(id).SingleOrDefaultAsync(x => x.Option.Id == optionId, ct);
        if (item == null) return Results.NotFound();
        var segments = await (from s in Rows<RouteSegment>()
                              join a in Rows<SegmentAssessment>() on s.Id equals a.SegmentId
                              where a.OptionId == optionId && s.AlternativeId == item.Alternative.Id
                              orderby s.Ordinal
                              select new { s.Ordinal, s.Points, s.Driving, s.Meters, a.Id, a.Level, a.Road, a.Covered }).ToListAsync(ct);
        var evidence = await archive.ReadAsync(segments.Select(s => s.Id).ToArray(), ct);
        var stops = await Rows<PlannedStop>().Where(x => x.OptionId == optionId).OrderBy(x => x.Start).ToListAsync(ct);
        var delta = active?.Started - active?.Departure ?? TimeSpan.Zero;
        var cursor = item.Option.Departure + delta;
        var itinerary = segments.Select(s =>
        {
            var start = cursor;
            cursor += s.Driving + TimeSpan.FromTicks(stops.Where(x => x.Segment == s.Ordinal).Sum(x => (x.End - x.Start).Ticks));
            var road = Read<ArchivedRoad>(s.Road);
            var passage = evidence[s.Id].ToArray();
            var worst = Worst(passage.Select(x => x.Weather), s.Level);
            var points = Read<Position[]>(s.Points);
            return new
            {
                s.Ordinal,
                start,
                end = cursor,
                s.Meters,
                s.Driving,
                s.Covered,
                s.Level,
                complete = s.Covered == s.Driving,
                road.Missing,
                road.PeakIndex,
                road.Explanation,
                place = Routing.Localities.Between(points[0], points[^1]),
                condition = DrivingAdvice.Condition(worst?.Factors, worst?.Forecast.Conditions() ?? new(null, null, null, null)),
                advice = DrivingAdvice.Recommend(s.Level, worst?.Factors),
                retrieved = worst?.Forecast.Hour?.RetrievedUtc,
                points,
                road = Read<object>(s.Road),
                weather = (active == null ? passage : passage.Where(x => x.Weather == worst)).Select(x => new { sample = x.Row, observation = x.Weather })
            };
        }).ToArray();
        return Results.Ok(new
        {
            operation = active == null ? null : new
            {
                active.Status,
                active.Version,
                active.Started,
                active.Stale,
                active.AlertReason,
                active.Finished,
                active.Approved,
                active.Latest,
                delay = delta,
                departure = item.Option.Departure + delta,
                arrival = item.Option.Arrival + delta
            },
            item.Option,
            item.Alternative.Digest,
            item.Alternative.Blocked,
            item.Analysis.Policy,
            item.Analysis.Created,
            item.Analysis.Algorithm,
            summary = item.Option.Metrics == null ? null : Read<OptionMetrics>(item.Option.Metrics).Summary,
            sources = evidence.SelectMany(x => x).Select(x => x.Weather.Forecast.Hour?.Provider).OfType<string>().Distinct().Order(),
            stops = stops.Select(s => new { s.Id, s.Activity, s.Segment, start = s.Start + delta, end = s.End + delta }),
            itinerary,
            alerts = active == null ? null : (await SegmentAlerts(active).AsNoTracking().OrderBy(w => w.Due).ToListAsync(ct)).Select(Show),
            notices = Read<Analysis.Itinerary>(item.Alternative.Geometry).Notices
        });
    }
}

public class RouteLinks(RouteCastDbContext db) : IRouteLinks
{
    public Task<List<VehicleLink>> ScheduledAsync(Guid company, Guid vehicle, CancellationToken ct) =>
        db.Set<PlannedRoute>().Where(p => p.CompanyId == company && p.VehicleId == vehicle &&
            (p.Status == PlanStatus.Scheduled || p.Status == PlanStatus.Alert)).OrderBy(p => p.Id)
            .Select(p => new VehicleLink(p.Id, p.Version, p.Departure)).ToListAsync(ct);
}
