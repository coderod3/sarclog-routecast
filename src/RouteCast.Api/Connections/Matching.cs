using Microsoft.EntityFrameworkCore;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Connections;

public sealed partial class ConnectionService
{
    private sealed record Pair(Guid OfferId, Guid DemandId, double PickupMeters, double DeliveryMeters,
        double PickupSeconds, double DeliverySeconds);
    private sealed record Fit(Pair Pair, DateTimeOffset PickupAt, decimal Utilization, decimal Index, RiskLevel Level,
        decimal Score, Mismatch? Mismatch);

    // Sem filtro, compara todos os registros ativos. Com filtro, basta a oferta ou a demanda estar na lista.
    private async Task Match(Guid[]? offers, Guid[]? demands, CancellationToken ct)
    {
        bool all = offers == null && demands == null;
        Guid[] offerIds = offers ?? [], demandIds = demands ?? [];
        var now = Now;
        var fits = await Evaluate(await Pairs(all, offerIds, demandIds, now, ct), ct);
        var matched = fits.Keys.ToArray();
        var known = await Opportunities.Where(o => all
            ? matched.Contains(o.OfferId) || o.Status == OpportunityStatus.Suggested || o.Status == OpportunityStatus.Interested
            : offerIds.Contains(o.OfferId) || demandIds.Contains(o.DemandId)).ToListAsync(ct);
        foreach (var item in known)
        {
            if (!fits.GetValueOrDefault(item.OfferId, []).TryGetValue(item.DemandId, out var fit)) fit = null;
            if (item.Status == OpportunityStatus.Connected)
            {
                if (fit != null) Update(item, fit);
                continue;
            }
            if (item.Status is OpportunityStatus.Declined or OpportunityStatus.Cancelled) continue;
            if (fit is { Mismatch: null })
            {
                Update(item, fit);
                if (item.Status is OpportunityStatus.Suggested or OpportunityStatus.Interested) continue;
                item.Status = OpportunityStatus.Suggested;
                item.InterestedCompanyId = null;
                item.InterestedAt = null;
                Suggest(item);
            }
            else if (ConnectionPolicy.Current(item.Status, item.PickupAt, now) is OpportunityStatus.Suggested or OpportunityStatus.Interested)
            {
                if (item.InterestedCompanyId is { } company) Notify(company, "ConnectionClosed", item);
                item.Status = OpportunityStatus.Closed;
            }
        }
        var existing = known.Select(o => (o.OfferId, o.DemandId)).ToHashSet();
        var wanted = fits.Values.SelectMany(f => f.Keys).Distinct().ToArray();
        var owners = await Demands.Where(d => wanted.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.CompanyId, ct);
        var sources = await Offers.Where(o => matched.Contains(o.Id)).Select(o => new { o.Id, o.CompanyId })
            .ToDictionaryAsync(o => o.Id, o => o.CompanyId, ct);
        foreach (var fit in fits.Values.SelectMany(f => f.Values).Where(f => f.Mismatch == null && !existing.Contains((f.Pair.OfferId, f.Pair.DemandId))))
        {
            var item = new Opportunity
            {
                OfferCompanyId = sources[fit.Pair.OfferId],
                OfferId = fit.Pair.OfferId,
                DemandCompanyId = owners[fit.Pair.DemandId],
                DemandId = fit.Pair.DemandId,
                Created = now
            };
            Update(item, fit);
            db.Add(item);
            Suggest(item);
        }
    }

    private void Suggest(Opportunity item)
    {
        Notify(item.OfferCompanyId, "NewOpportunities", item);
        Notify(item.DemandCompanyId, "NewOpportunities", item);
    }

    private static void Update(Opportunity item, Fit fit)
    {
        item.PickupAt = fit.PickupAt.ToUniversalTime();
        item.RiskIndex = fit.Index;
        item.Level = fit.Level;
        if (item.Status == OpportunityStatus.Connected) return;
        item.DetourMeters = 2 * (fit.Pair.PickupMeters + fit.Pair.DeliveryMeters);
        item.Utilization = fit.Utilization;
        item.Score = fit.Score;
    }

    private Task<List<Pair>> Pairs(bool all, Guid[] offers, Guid[] demands, DateTimeOffset now, CancellationToken ct) =>
        db.Database.SqlQuery<Pair>($"""
            SELECT o."Id" AS "OfferId", d."Id" AS "DemandId",
                   ST_Distance(o."Path", d."Origin") AS "PickupMeters", ST_Distance(o."Path", d."Destination") AS "DeliveryMeters",
                   ST_InterpolatePoint(o."Path"::geometry, d."Origin"::geometry) AS "PickupSeconds",
                   ST_InterpolatePoint(o."Path"::geometry, d."Destination"::geometry) AS "DeliverySeconds"
            FROM "CapacityOffer" o
            JOIN "TransportDemand" d ON d."CompanyId" <> o."CompanyId"
              AND ST_DWithin(o."Path", d."Origin", {settings.RadiusMeters}) AND ST_DWithin(o."Path", d."Destination", {settings.RadiusMeters})
            LEFT JOIN "Opportunity" p ON p."OfferId" = o."Id" AND p."DemandId" = d."Id" AND p."Status" = 2
            JOIN "Companies" c ON c."Id" = o."CompanyId" AND c."Active"
            JOIN "Companies" e ON e."Id" = d."CompanyId" AND e."Active"
            WHERE o."Evidence" IS NOT NULL AND o."Arrival" > {now} AND ({all} OR o."Id" = ANY({offers}) OR d."Id" = ANY({demands}))
              AND (p."Id" IS NOT NULL OR o."Status" = 0 AND d."Status" = 0 AND d."PickupUntil" > {now})
            """).ToListAsync(ct);

    private async Task<Dictionary<Guid, Dictionary<Guid, Fit>>> Evaluate(List<Pair> pairs, CancellationToken ct)
    {
        var offerIds = pairs.Select(p => p.OfferId).Distinct().ToArray();
        var demandIds = pairs.Select(p => p.DemandId).Distinct().ToArray();
        var loads = await (from d in Demands
                           join c in db.CargoTypes on new { d.CompanyId, Id = d.CargoId } equals new { c.CompanyId, c.Id }
                           where demandIds.Contains(d.Id)
                           select new { d.Id, Load = new Load(d.Kg, d.CubicMeters, c.Category, c.Profile, d.PickupFrom, d.PickupUntil) })
            .AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Load, ct);
        var result = new Dictionary<Guid, Dictionary<Guid, Fit>>();
        foreach (var group in pairs.GroupBy(p => p.OfferId))
        {
            var offer = await Offers.AsNoTracking().Where(o => o.Id == group.Key).Select(o =>
                new { o.Departure, o.Kg, o.CubicMeters, o.Body, o.High, o.Refrigerated, o.Evidence }).SingleAsync(ct);
            var evidence = Read<RouteEvidence>(offer.Evidence!);
            var space = new Space(offer.Kg, offer.CubicMeters, offer.Body, offer.Refrigerated);
            result[group.Key] = group.ToDictionary(p => p.DemandId, p =>
            {
                var load = loads[p.DemandId];
                var risk = CargoRisk.Assess(evidence.Route, new(offer.Body, offer.High), load.Profile);
                var pickup = TimeSpan.FromSeconds(p.PickupSeconds);
                var crossing = new Crossing(p.PickupMeters, p.DeliveryMeters, pickup, TimeSpan.FromSeconds(p.DeliverySeconds),
                    CargoRisk.PassageAt(offer.Departure, pickup, evidence.Stops));
                var mismatch = crossing.PickupAt <= Now ? Mismatch.Date : Compatibility.Check(space, load, crossing, risk, settings.RadiusMeters);
                bool scored = space is { Kg: > 0, CubicMeters: > 0 };
                return new Fit(p, crossing.PickupAt, scored ? Compatibility.Utilization(space, load) : 0, risk.Index ?? 0,
                    risk.Maximum ?? RiskLevel.Critical, scored ? Compatibility.Score(space, load, crossing, risk.Index ?? 0, settings.RadiusMeters) : 0, mismatch);
            });
        }
        return result;
    }
}
