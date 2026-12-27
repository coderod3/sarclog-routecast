using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Analysis;
using RouteCast.Api.Planning;
using RouteCast.Api.Routing;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Connections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record OfferForm([property: JsonRequired] OfferKind Kind, decimal Kg, decimal CubicMeters, Guid? PlanId = null,
    Guid? VehicleId = null, Place? Origin = null, Place? Destination = null, DateTimeOffset? Departure = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record SpaceForm(decimal Kg, decimal CubicMeters);

public sealed partial class ConnectionService
{
    private static readonly CargoRiskProfile Neutral = Registration.Defaults(CargoCategory.General);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

    private static bool Active(PlannedRoute plan) => plan.Status is PlanStatus.Scheduled or PlanStatus.Alert;

    private async Task<(decimal Kg, decimal CubicMeters)?> Limit(OfferKind kind, Guid vehicleId, Guid? planId, CancellationToken ct)
    {
        var vehicle = await db.Vehicles.AsNoTracking().SingleOrDefaultAsync(v => v.CompanyId == tenant.Id && v.Id == vehicleId && v.Active, ct);
        if (vehicle == null) return null;
        var kg = Math.Min(vehicle.CapacityKg, vehicle.GrossKg - vehicle.TareKg ?? vehicle.CapacityKg);
        if (kind != OfferKind.Trip) return (kg, vehicle.CapacityCubicMeters);
        var draft = Read<Draft>(await db.Set<PlannedRoute>().Where(p => p.CompanyId == tenant.Id && p.Id == planId)
            .Select(p => p.Draft).SingleAsync(ct));
        return (kg - draft.LoadKg, vehicle.CapacityCubicMeters - (draft.VolumeM3 ?? 0));
    }

    public async Task<IResult> Publish(OfferForm form, CancellationToken ct)
    {
        if (!Enum.IsDefined(form.Kind)) return Results.BadRequest();
        var offer = new CapacityOffer { CompanyId = tenant.Id, Kind = form.Kind, Kg = form.Kg, CubicMeters = form.CubicMeters, Created = Now };
        Position from, to;
        if (form.Kind == OfferKind.Spot)
        {
            if (form.Origin?.Valid != true || form.Destination?.Valid != true) return Invalid("InvalidPlace");
            if (RouteSegmenter.Distance(form.Origin.Point, form.Destination.Point) < 1) return Invalid("SamePlace");
            if (form.VehicleId == null || form.Departure is not { } departure || departure <= Now || departure > Now.AddDays(365))
                return Invalid("InvalidDate");
            (offer.VehicleId, offer.Departure) = (form.VehicleId.Value, departure.ToUniversalTime());
            (offer.OriginLabel, offer.DestinationLabel) = (form.Origin.Label.Trim(), form.Destination.Label.Trim());
            (from, to) = (form.Origin.Point, form.Destination.Point);
        }
        else
        {
            var plan = await db.Set<PlannedRoute>().AsNoTracking().SingleOrDefaultAsync(p => p.CompanyId == tenant.Id && p.Id == form.PlanId, ct);
            if (plan == null) return Results.NotFound();
            if (!Active(plan) || form.Kind == OfferKind.Trip && plan.Departure <= Now) return Results.Conflict();
            if (await Offers.AnyAsync(o => o.CompanyId == tenant.Id && o.PlanId == plan.Id && o.Kind == form.Kind &&
                o.Status != OfferStatus.Closed, ct)) return Refused("AlreadyOffered");
            var draft = Read<Draft>(plan.Draft);
            bool back = form.Kind == OfferKind.Return;
            var (start, end) = back ? (draft.Destination, draft.Origin) : (draft.Origin, draft.Destination);
            (offer.PlanId, offer.VehicleId) = (plan.Id, plan.VehicleId);
            (offer.OriginLabel, offer.DestinationLabel) = (start.Label.Trim(), end.Label.Trim());
            (from, to) = (start.Point, end.Point);
            var option = await Current(plan, ct);
            if (back) offer.Departure = option.Arrival;
            else await Follow(offer, option, ct);
        }
        if (await Limit(form.Kind, offer.VehicleId, offer.PlanId, ct) is not { } limit) return Results.NotFound();
        if (form.Kg <= 0 || form.CubicMeters <= 0 || form.Kg > limit.Kg || form.CubicMeters > limit.CubicMeters) return Invalid("Capacity");
        var vehicle = await db.Vehicles.AsNoTracking().Include(v => v.Type).SingleAsync(v => v.CompanyId == tenant.Id && v.Id == offer.VehicleId, ct);
        (offer.Body, offer.High, offer.Refrigerated) = (vehicle.Type.Body, vehicle.High ?? false, vehicle.Refrigerated);
        if (form.Kind != OfferKind.Trip)
        {
            if (vehicle is not { WidthCm: { } width, LengthCm: { } length, GrossKg: { } gross, TareKg: { } tare }) return Invalid("VehicleDimensions");
            var truck = new TruckProfile(vehicle.Type.HeightCm, width, length, gross, tare + (int)decimal.Ceiling(form.Kg));
            Itinerary[] found;
            try
            {
                found = await routes.RoutesAsync(new(from, to, truck, new(offer.Body, offer.High), Neutral, offer.Departure, WindowHours: 0), ct);
            }
            catch (Exception e) when (e is HttpRequestException or InvalidDataException or TimeoutException or InvalidOperationException ||
                e is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Json(new { error = "ReturnRouteFailed" }, statusCode: 502);
            }
            var itinerary = found.FirstOrDefault(r => !r.Blocked);
            if (itinerary == null) return Refused("RouteBlocked");
            offer.Itinerary = Json(itinerary);
            offer.Path = RouteEvidence.Trace(itinerary);
            if (await Analyze(offer, offer.Departure, ct) is not { } outcome) return Invalid("RouteTooLong");
            outcome.Apply(offer);
        }
        var result = await Change(async () =>
        {
            if (offer.PlanId is { } planId && !await db.Set<PlannedRoute>().AnyAsync(p => p.CompanyId == tenant.Id && p.Id == planId &&
                (p.Status == PlanStatus.Scheduled || p.Status == PlanStatus.Alert), ct)) return Results.Conflict();
            db.Add(offer);
            await db.SaveChangesAsync(ct);
            await Match([offer.Id], null, ct);
            return Results.Ok(new { offer.Id });
        }, ct);
        if (offer.Evidence == null) queue.Post(new(offer.CompanyId, Offer: offer.Id));
        return result;
    }

    private sealed record Outcome(DateTimeOffset Departure, DateTimeOffset Arrival, RouteEvidence? Evidence, DateTimeOffset Checked)
    {
        public void Apply(CapacityOffer offer)
        {
            if (Evidence != null || (offer.Departure - Departure).Duration() > Tolerance) offer.Evidence = Evidence == null ? null : Json(Evidence);
            (offer.Departure, offer.Arrival) = (Departure, Arrival);
            if (Evidence != null) offer.Checked = Checked;
        }
    }

    private async Task<Outcome?> Analyze(CapacityOffer offer, DateTimeOffset departure, CancellationToken ct)
    {
        var itinerary = Read<Itinerary>(offer.Itinerary!);
        var vehicle = await db.Vehicles.AsNoTracking().Include(v => v.Type).SingleAsync(v => v.CompanyId == offer.CompanyId && v.Id == offer.VehicleId, ct);
        var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == offer.CompanyId, ct);
        var journey = DrivingSchedule.WithStops(departure.AddDays(30), departure, RouteSegmenter.Split(itinerary.Sections).Segments.Select(s => s.Duration),
            company.Meal, TimeSpan.FromHours(company.DailyHours));
        if (journey.Departure is not { } start) return null;
        var arrival = (departure + (journey.DesiredArrival - start)).ToUniversalTime();
        RouteEvidence? evidence = null;
        try
        {
            var points = itinerary.Sections;
            var report = await engine.Run(new(points[0].Geometry[0], points[^1].Geometry[^1],
                new(vehicle.Type.HeightCm, vehicle.WidthCm ?? 0, vehicle.LengthCm ?? 0, vehicle.GrossKg ?? 0, vehicle.GrossKg ?? 0),
                new(offer.Body, offer.High), Neutral, arrival, true, company.Meal, company.DailyHours, 0), [itinerary], ct);
            var candidate = report.Routes.Single().Candidates.SingleOrDefault();
            if (candidate != null) evidence = RouteEvidence.From(candidate);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or ArgumentException or TimeoutException or
            InvalidOperationException || e is OperationCanceledException && !ct.IsCancellationRequested)
        { }
        return new(departure, arrival, evidence, Now);
    }

    private async Task<OptionRecord> Current(PlannedRoute plan, CancellationToken ct)
    {
        var approved = await (from o in db.Set<OptionRecord>()
                              join a in db.Set<RouteAlternative>() on o.AlternativeId equals a.Id
                              where o.CompanyId == plan.CompanyId && o.Id == plan.Approved
                              select new { Option = o, a.Digest, a.AnalysisId }).AsNoTracking().SingleAsync(ct);
        if (approved.AnalysisId == plan.Latest) return approved.Option;
        return await (from o in db.Set<OptionRecord>()
                      join a in db.Set<RouteAlternative>() on o.AlternativeId equals a.Id
                      where o.CompanyId == plan.CompanyId && a.AnalysisId == plan.Latest && a.Digest == approved.Digest
                      select o).AsNoTracking().SingleAsync(ct);
    }

    private async Task Follow(CapacityOffer offer, OptionRecord option, CancellationToken ct)
    {
        var rows = await (from a in db.Set<SegmentAssessment>()
                          join s in db.Set<RouteSegment>() on a.SegmentId equals s.Id
                          where a.CompanyId == offer.CompanyId && a.OptionId == option.Id
                          orderby s.Ordinal
                          select new { a.Id, a.Road, s.Driving }).ToListAsync(ct);
        var weather = await archive.ReadAsync(rows.Select(r => r.Id).ToArray(), ct);
        var stops = await db.Set<PlannedStop>().Where(s => s.CompanyId == offer.CompanyId && s.OptionId == option.Id)
            .Select(s => new Halt(s.Start, s.End)).ToListAsync(ct);
        var evidence = RouteEvidence.From(rows.Select(r => (r.Driving, Read<ArchivedRoad>(r.Road).Road,
            weather[r.Id].Select(w => w.Weather.Forecast).ToArray())), stops);
        var geometry = await db.Set<RouteAlternative>().Where(a => a.CompanyId == offer.CompanyId && a.Id == option.AlternativeId)
            .Select(a => a.Geometry).SingleAsync(ct);
        offer.Path = RouteEvidence.Trace(Read<Itinerary>(geometry));
        offer.OptionId = option.Id;
        offer.Evidence = evidence == null ? null : Json(evidence);
        offer.Checked = weather.SelectMany(w => w).Min(w => w.Weather.Forecast.Hour?.RetrievedUtc);
        (offer.Departure, offer.Arrival) = (option.Departure, option.Arrival);
    }

    public Task<IResult> Resize(Guid id, SpaceForm form, CancellationToken ct) => Change(async () =>
    {
        var offer = await Offers.SingleOrDefaultAsync(o => o.CompanyId == tenant.Id && o.Id == id, ct);
        if (offer == null) return Results.NotFound();
        if (offer.Status == OfferStatus.Closed) return Results.Conflict();
        var sold = await (from o in Opportunities
                          join d in Demands on o.DemandId equals d.Id
                          where o.OfferId == id && o.Status == OpportunityStatus.Connected
                          select new { d.Kg, d.CubicMeters }).ToListAsync(ct);
        if (await Limit(offer.Kind, offer.VehicleId, offer.PlanId, ct) is not { } limit) return Results.Conflict();
        if (form.Kg <= 0 || form.CubicMeters <= 0 || form.Kg > limit.Kg - sold.Sum(d => d.Kg) ||
            form.CubicMeters > limit.CubicMeters - sold.Sum(d => d.CubicMeters)) return Invalid("Capacity");
        (offer.Kg, offer.CubicMeters, offer.Status) = (form.Kg, form.CubicMeters, OfferStatus.Open);
        await db.SaveChangesAsync(ct);
        await Match([id], null, ct);
        return Results.NoContent();
    }, ct);

    public Task<IResult> CloseOffer(Guid id, CancellationToken ct) => Change(async () =>
    {
        var offer = await Offers.SingleOrDefaultAsync(o => o.CompanyId == tenant.Id && o.Id == id, ct);
        if (offer == null) return Results.NotFound();
        offer.Status = OfferStatus.Closed;
        await db.SaveChangesAsync(ct);
        await Match([id], null, ct);
        return Results.NoContent();
    }, ct);

    public async Task<IResult> Refresh(Guid id, CancellationToken ct)
    {
        var offer = await Offers.AsNoTracking().SingleOrDefaultAsync(o => o.CompanyId == tenant.Id && o.Id == id, ct);
        if (offer == null) return Results.NotFound();
        if (offer.Itinerary == null || offer.Status == OfferStatus.Closed) return Results.Conflict();
        var departure = offer.Departure;
        if (offer.PlanId is { } planId)
        {
            var plan = await db.Set<PlannedRoute>().AsNoTracking().SingleAsync(p => p.CompanyId == tenant.Id && p.Id == planId, ct);
            if (plan.Status != PlanStatus.Cancelled) departure = await Returns(plan, ct);
        }
        if (departure <= Now) return Results.Conflict();
        var outcome = await Analyze(offer, departure, ct);
        if (outcome == null) return Invalid("RouteTooLong");
        return await Change(async () =>
        {
            var current = await Offers.SingleAsync(o => o.CompanyId == tenant.Id && o.Id == id, ct);
            if (current.Status == OfferStatus.Closed) return Results.Conflict();
            bool moved = (current.Departure - outcome.Departure).Duration() > Tolerance;
            outcome.Apply(current);
            await db.SaveChangesAsync(ct);
            await Match([id], null, ct);
            if (moved) await Moved(id, ct);
            return Results.Ok(new { complete = outcome.Evidence != null });
        }, ct);
    }

    private async Task<DateTimeOffset> Returns(PlannedRoute plan, CancellationToken ct)
    {
        var arrival = (await Current(plan, ct)).Arrival;
        return plan.Started == null ? arrival : arrival + (plan.Started.Value - plan.Departure!.Value);
    }

    private async Task Moved(Guid offer, CancellationToken ct)
    {
        foreach (var item in await Opportunities.Where(o => o.OfferId == offer && o.Status == OpportunityStatus.Connected).ToListAsync(ct))
            Notify(item.DemandCompanyId, "ConnectionChanged", item);
    }

    // Alinha as ofertas da viagem ao estado atual dela. Pode ser repetido sem efeito quando nada mudou.
    public async Task Synchronize(Guid planId, CancellationToken ct)
    {
        try
        {
            if (!await Offers.AnyAsync(o => o.CompanyId == tenant.Id && o.PlanId == planId && o.Status != OfferStatus.Closed, ct)) return;
            var late = new List<Guid>();
            await Change(async () =>
            {
                var plan = await db.Set<PlannedRoute>().AsNoTracking().SingleAsync(p => p.CompanyId == tenant.Id && p.Id == planId, ct);
                foreach (var offer in await Offers.Where(o => o.CompanyId == tenant.Id && o.PlanId == planId && o.Status != OfferStatus.Closed).ToListAsync(ct))
                {
                    var reopened = new List<Guid>();
                    if (plan.Status == PlanStatus.Cancelled) reopened = await Release(offer, ct);
                    else if (offer.Kind == OfferKind.Return)
                    {
                        if (plan.Approved != null && (await Returns(plan, ct) - offer.Departure).Duration() > Tolerance) late.Add(offer.Id);
                        continue;
                    }
                    else if (!Active(plan)) offer.Status = OfferStatus.Closed;
                    else
                    {
                        var option = await Current(plan, ct);
                        if (option.Id == offer.OptionId) continue;
                        bool moved = (option.Departure - offer.Departure).Duration() > Tolerance;
                        await Follow(offer, option, ct);
                        if (moved) await Moved(offer.Id, ct);
                    }
                    await db.SaveChangesAsync(ct);
                    await Match([offer.Id], reopened.Count == 0 ? null : [.. reopened], ct);
                    await db.SaveChangesAsync(ct);
                }
                return Results.NoContent();
            }, ct);
            foreach (var id in late) queue.Post(new(tenant.Id, Offer: id));
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogError("Offers of a trip not synchronized ({Error}).\n{Trace}", e.GetType().Name, e.StackTrace);
        }
    }

    private async Task<List<Guid>> Release(CapacityOffer offer, CancellationToken ct)
    {
        offer.Status = OfferStatus.Closed;
        var released = await Opportunities.Where(o => o.OfferId == offer.Id && o.Status == OpportunityStatus.Connected).ToListAsync(ct);
        foreach (var item in released)
        {
            item.Status = OpportunityStatus.Cancelled;
            var demand = await Demands.SingleAsync(d => d.CompanyId == item.DemandCompanyId && d.Id == item.DemandId, ct);
            demand.Status = DemandStatus.Open;
            Notify(item.DemandCompanyId, "ConnectionCancelled", item);
        }
        return [.. released.Select(o => o.DemandId)];
    }

    public async Task Review(CancellationToken ct)
    {
        await Change(async () =>
        {
            await Match(null, null, ct);
            return Results.NoContent();
        }, ct);
    }
}
