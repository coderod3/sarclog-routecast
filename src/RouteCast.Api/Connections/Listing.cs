using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RouteCast.Api.Accounts;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Connections;

public sealed partial class ConnectionService
{
    private const int PageSize = 100;

    private sealed class Row
    {
        public required Opportunity Item { get; init; }
        public required CapacityOffer Offer { get; init; }
        public required TransportDemand Demand { get; init; }
        public required CargoCategory Category { get; init; }
        public required string VehicleCategory { get; init; }
        public required Company Supplier { get; init; }
        public required Company Client { get; init; }
    }

    private IQueryable<Row> Rows() =>
        from item in Mine.AsNoTracking()
        join offer in Offers on item.OfferId equals offer.Id
        join demand in Demands on item.DemandId equals demand.Id
        join cargo in db.CargoTypes on new { demand.CompanyId, Id = demand.CargoId } equals new { cargo.CompanyId, cargo.Id }
        join vehicle in db.Vehicles on new { offer.CompanyId, Id = offer.VehicleId } equals new { vehicle.CompanyId, vehicle.Id }
        join supplier in db.Companies on item.OfferCompanyId equals supplier.Id
        join client in db.Companies on item.DemandCompanyId equals client.Id
        select new Row
        {
            Item = item,
            Offer = offer,
            Demand = demand,
            Category = cargo.Category,
            VehicleCategory = vehicle.Type.Category,
            Supplier = supplier,
            Client = client
        };

    // O endereço exato só aparece depois do aceite. Antes dele, a outra empresa vê a cidade.
    internal static string Short(string label)
    {
        var place = Locality(label);
        return place.StartsWith("Local ", StringComparison.Ordinal) ? label : place.Split(',')[0];
    }

    internal static string Locality(string label)
    {
        var parts = Regex.Split(label, @",\s*|\s-\s|\s·\s").Select(p => p.Trim()).Where(p => p != "").ToArray();
        int state = Array.FindLastIndex(parts, p => Regex.IsMatch(p, @"\A[A-Z]{2}\z"));
        return state > 0 ? $"{parts[state - 1]}, {parts[state]}" : "Local informado após o aceite";
    }

    private static string Name(Company company, bool connected) => connected ? company.Name : company.Kind switch
    {
        AccountKind.Producer => "Produtor rural",
        AccountKind.Independent => "Motorista autônomo",
        _ => company.Name
    };

    private object Describe(Row x)
    {
        bool supplier = x.Item.OfferCompanyId == tenant.Id;
        var status = ConnectionPolicy.Current(x.Item.Status, x.Item.PickupAt, Now);
        bool open = status is OpportunityStatus.Connected or OpportunityStatus.Cancelled;
        string Label(string value, bool own) => own || open ? value : Locality(value);
        return new
        {
            x.Item.Id,
            status,
            supplier,
            company = Name(supplier ? x.Client : x.Supplier, open),
            interested = x.Item.InterestedCompanyId == null ? (bool?)null : x.Item.InterestedCompanyId == tenant.Id,
            x.Offer.Kind,
            planId = supplier ? x.Offer.PlanId : null,
            from = Label(x.Demand.OriginLabel, !supplier),
            to = Label(x.Demand.DestinationLabel, !supplier),
            routeFrom = Label(x.Offer.OriginLabel, supplier),
            routeTo = Label(x.Offer.DestinationLabel, supplier),
            x.Offer.Departure,
            x.Offer.Arrival,
            x.Item.PickupAt,
            x.Demand.PickupFrom,
            x.Demand.PickupUntil,
            detourKm = Math.Round(x.Item.DetourMeters / 1000),
            utilization = Math.Round(x.Item.Utilization * 100),
            x.Item.RiskIndex,
            x.Item.Level,
            x.Item.Score,
            x.Category,
            x.Demand.Kg,
            x.Demand.CubicMeters,
            freeKg = x.Offer.Kg,
            freeCubicMeters = x.Offer.CubicMeters,
            vehicle = x.VehicleCategory,
            x.Offer.Body,
            x.Offer.Refrigerated,
            x.Offer.Checked,
            x.Item.InterestedAt,
            x.Item.DecidedAt
        };
    }

    public async Task<IResult> List(CancellationToken ct)
    {
        var now = Now;
        var plans = await Offers.Where(o => o.CompanyId == tenant.Id && o.PlanId != null && o.Status != OfferStatus.Closed && o.Arrival > now)
            .Select(o => o.PlanId!.Value).Distinct().ToListAsync(ct);
        foreach (var plan in plans) await Synchronize(plan, ct);
        var opportunities = await Rows().Where(x => x.Item.Status == OpportunityStatus.Connected && x.Offer.Arrival > now.AddDays(-7) ||
            (x.Item.Status == OpportunityStatus.Suggested || x.Item.Status == OpportunityStatus.Interested) && x.Item.PickupAt > now ||
            x.Item.InterestedCompanyId == tenant.Id && x.Item.PickupAt > now.AddDays(-7) && x.Item.Status != OpportunityStatus.Suggested)
            .OrderByDescending(x => x.Item.Score).ThenBy(x => x.Item.Id).Take(PageSize).ToListAsync(ct);
        var company = await db.Companies.Where(c => c.Id == tenant.Id).Select(c => c.Plan).SingleAsync(ct);
        return Results.Ok(new
        {
            limit = ConnectionPolicy.MonthlyLimit(company),
            used = await Used(ct),
            radiusKm = settings.RadiusMeters / 1000,
            opportunities = opportunities.Select(Describe),
            offers = await Offers.AsNoTracking().Where(o => o.CompanyId == tenant.Id && o.Status != OfferStatus.Closed && o.Arrival > now)
                .OrderBy(o => o.Departure).Take(PageSize).Select(o => new
                {
                    o.Id,
                    o.PlanId,
                    o.VehicleId,
                    o.Kind,
                    o.Status,
                    from = o.OriginLabel,
                    to = o.DestinationLabel,
                    o.Departure,
                    o.Arrival,
                    o.Kg,
                    o.CubicMeters,
                    o.Checked,
                    ready = o.Evidence != null,
                    matches = Opportunities.Count(x => x.OfferId == o.Id && x.PickupAt > now &&
                        (x.Status == OpportunityStatus.Suggested || x.Status == OpportunityStatus.Interested)),
                    connected = Opportunities.Count(x => x.OfferId == o.Id && x.Status == OpportunityStatus.Connected)
                }).ToListAsync(ct),
            demands = (await Demands.AsNoTracking().Where(d => d.CompanyId == tenant.Id && d.Status != DemandStatus.Closed && d.PickupUntil > now.AddDays(-7))
                .OrderBy(d => d.PickupFrom).Take(PageSize).Select(d => new
                {
                    Item = d,
                    matches = Opportunities.Count(x => x.DemandId == d.Id && x.PickupAt > now &&
                        (x.Status == OpportunityStatus.Suggested || x.Status == OpportunityStatus.Interested))
                }).ToListAsync(ct)).Select(d => new
                {
                    d.Item.Id,
                    d.Item.CargoId,
                    d.Item.Status,
                    expired = d.Item.Status == DemandStatus.Open && d.Item.PickupUntil <= now,
                    origin = new Planning.Place(d.Item.OriginLabel, d.Item.Origin.Y, d.Item.Origin.X),
                    destination = new Planning.Place(d.Item.DestinationLabel, d.Item.Destination.Y, d.Item.Destination.X),
                    d.Item.PickupFrom,
                    d.Item.PickupUntil,
                    d.Item.Kg,
                    d.Item.CubicMeters,
                    d.matches
                })
        });
    }

    public async Task<IResult> Detail(Guid id, CancellationToken ct)
    {
        var row = await Rows().SingleOrDefaultAsync(x => x.Item.Id == id, ct);
        if (row == null) return Results.NotFound();
        bool supplier = row.Item.OfferCompanyId == tenant.Id, connected = row.Item.Status == OpportunityStatus.Connected;
        object At(Coordinate c, bool own) =>
            new { latitude = Math.Round(c.Y, own || connected ? 5 : 2), longitude = Math.Round(c.X, own || connected ? 5 : 2) };
        var path = Outline(row.Offer.Path.Coordinates, supplier || connected ? 500 : 5000);
        return Results.Ok(new
        {
            opportunity = Describe(row),
            path = path.Select(c => At(c, supplier)),
            pickup = At(row.Demand.Origin.Coordinate, !supplier),
            delivery = At(row.Demand.Destination.Coordinate, !supplier),
            contact = connected ? await Contact(supplier ? row.Client : row.Supplier,
                supplier ? row.Item.DemandUserId : row.Item.OfferUserId, ct) : null
        });
    }

    private static List<Coordinate> Outline(Coordinate[] path, double meters)
    {
        var kept = new List<Coordinate> { path[0] };
        foreach (var point in path[1..^1])
            if (RouteSegmenter.Distance(new(kept[^1].Y, kept[^1].X), new(point.Y, point.X)) >= meters) kept.Add(point);
        kept.Add(path[^1]);
        return kept;
    }

    private async Task<object?> Contact(Company company, Guid? user, CancellationToken ct) =>
        await db.Memberships.Where(m => m.CompanyId == company.Id && m.Active && m.Confirmed && m.User.Role == UserRole.Manager)
            .OrderByDescending(m => m.UserId == user).ThenBy(m => m.UserId)
            .Select(m => new { m.User.Name, m.User.Email, company.Phone, company = company.Name }).FirstOrDefaultAsync(ct);

    public async Task<IResult> History(DateTimeOffset? from, DateTimeOffset? until, bool csv, CancellationToken ct)
    {
        if (from >= until) return Results.BadRequest();
        var rows = Rows().Where(x => x.Item.Status == OpportunityStatus.Connected);
        if (from.HasValue) rows = rows.Where(x => x.Item.DecidedAt >= from.Value.ToUniversalTime());
        if (until.HasValue) rows = rows.Where(x => x.Item.DecidedAt < until.Value.ToUniversalTime());
        var items = await rows.OrderByDescending(x => x.Item.DecidedAt).Take(csv ? 10000 : PageSize).ToListAsync(ct);
        if (!csv) return Results.Ok(items.Select(Describe));
        static string Text(string value) => "\"" + (value is ['=' or '+' or '-' or '@', ..] ? "'" : "") + value.Replace("\"", "\"\"") + "\"";
        return Results.Text("id,connected,role,company,from,to,pickup,kg,cubic_meters,detour_km,risk_index\r\n" + string.Join("\r\n",
            items.Select(x => string.Create(CultureInfo.InvariantCulture,
                $"{x.Item.Id},{x.Item.DecidedAt:O},{(x.Item.OfferCompanyId == tenant.Id ? "offer" : "demand")},{Text((x.Item.OfferCompanyId == tenant.Id ? x.Client : x.Supplier).Name)},{Text(x.Demand.OriginLabel)},{Text(x.Demand.DestinationLabel)},{x.Item.PickupAt:O},{x.Demand.Kg},{x.Demand.CubicMeters},{x.Item.DetourMeters / 1000:F0},{x.Item.RiskIndex:F1}"))), "text/csv");
    }
}
