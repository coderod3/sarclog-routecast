using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Api.Data;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;

namespace RouteCast.Api.Connections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record DemandForm(Place Origin, Place Destination, Guid CargoId, decimal Kg, decimal CubicMeters,
    DateTimeOffset PickupFrom, DateTimeOffset PickupUntil);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Answer([property: JsonRequired] bool Accept);

public sealed record ConnectionSettings(double RadiusMeters);

public sealed partial class ConnectionService(RouteCastDbContext db, Tenant tenant, TimeProvider clock, TimeZoneInfo zone,
    AnalysisArchive archive, IRouteSource routes, IAnalysisEngine engine, ConnectionSettings settings, ConnectionQueue queue,
    ILogger<ConnectionService> log)
{
    private readonly Dictionary<(Guid Company, string Message), Opportunity> notices = [];
    private DateTimeOffset Now => clock.GetUtcNow();
    private IQueryable<CapacityOffer> Offers => db.Set<CapacityOffer>();
    private IQueryable<TransportDemand> Demands => db.Set<TransportDemand>();
    private IQueryable<Opportunity> Opportunities => db.Set<Opportunity>();
    private static IResult Invalid(string error) => Results.BadRequest(new { error });
    private static IResult Refused(string error) => Results.Conflict(new { error });

    // Uma alteração envolve linhas de duas empresas. A trava única evita bloqueio cruzado entre elas.
    private async Task<IResult> Change(Func<Task<IResult>> work, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        notices.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('routecast-connections'))", ct);
        var result = await work();
        if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) return result;
        var deliveries = await Announce(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        foreach (var delivery in deliveries) queue.Post(new(delivery.CompanyId, Delivery: delivery.Id));
        return result;
    }

    private void Notify(Guid company, string message, Opportunity opportunity)
    {
        if (!notices.TryGetValue((company, message), out var best) || best.Score < opportunity.Score)
            notices[(company, message)] = opportunity;
    }

    private async Task<List<Work>> Announce(CancellationToken ct)
    {
        var companies = notices.Keys.Select(k => k.Company).Distinct().ToArray();
        var managers = (await db.Memberships.Where(m => companies.Contains(m.CompanyId) && m.Active && m.Confirmed &&
            m.User.Role == UserRole.Manager).Select(m => new { m.CompanyId, m.UserId }).ToListAsync(ct)).ToLookup(m => m.CompanyId);
        var now = Now;
        var items = notices.SelectMany(n => managers[n.Key.Company].Select(m => new Work
        {
            CompanyId = m.CompanyId,
            OpportunityId = n.Value.Id,
            Kind = WorkKind.Delivery,
            Key = $"connection/{n.Key.Message}/{n.Value.Id}/{m.UserId}/{now.UtcTicks}",
            Due = now,
            Ready = now,
            Recipient = m.UserId,
            Message = n.Key.Message
        })).ToList();
        db.AddRange(items);
        return items;
    }

    public async Task<IResult> Demand(Guid? id, DemandForm form, CancellationToken ct)
    {
        if (form.Origin?.Valid != true || form.Destination?.Valid != true) return Invalid("InvalidPlace");
        if (Domain.Routing.RouteSegmenter.Distance(form.Origin.Point, form.Destination.Point) < 1) return Invalid("SamePlace");
        if (form.PickupUntil <= form.PickupFrom || form.PickupUntil <= Now || form.PickupUntil > Now.AddDays(365)) return Invalid("InvalidWindow");
        if (form.Kg <= 0 || form.CubicMeters <= 0) return Invalid("Capacity");
        return await Change(async () =>
        {
            if (!await db.CargoTypes.AnyAsync(c => c.CompanyId == tenant.Id && c.Id == form.CargoId, ct)) return Results.NotFound();
            var demand = id == null ? new TransportDemand { CompanyId = tenant.Id, Created = Now }
                : await Demands.SingleOrDefaultAsync(d => d.CompanyId == tenant.Id && d.Id == id, ct);
            if (demand == null) return Results.NotFound();
            if (demand.Status != DemandStatus.Open) return Results.Conflict();
            if (id != null && await Opportunities.AnyAsync(o => o.DemandId == id && o.Status == OpportunityStatus.Interested &&
                o.InterestedCompanyId != tenant.Id && o.PickupAt > Now, ct)) return Refused("PendingInterest");
            demand.CargoId = form.CargoId;
            demand.OriginLabel = form.Origin.Label.Trim();
            demand.DestinationLabel = form.Destination.Label.Trim();
            demand.Origin = RouteEvidence.At(form.Origin.Point);
            demand.Destination = RouteEvidence.At(form.Destination.Point);
            demand.PickupFrom = form.PickupFrom.ToUniversalTime();
            demand.PickupUntil = form.PickupUntil.ToUniversalTime();
            demand.Kg = form.Kg;
            demand.CubicMeters = form.CubicMeters;
            if (id == null) db.Add(demand);
            await db.SaveChangesAsync(ct);
            await Match(null, [demand.Id], ct);
            return Results.Ok(new { demand.Id });
        }, ct);
    }

    public Task<IResult> CloseDemand(Guid id, CancellationToken ct) => Change(async () =>
    {
        var demand = await Demands.SingleOrDefaultAsync(d => d.CompanyId == tenant.Id && d.Id == id, ct);
        if (demand == null) return Results.NotFound();
        if (demand.Status == DemandStatus.Connected) return Results.Conflict();
        demand.Status = DemandStatus.Closed;
        await db.SaveChangesAsync(ct);
        await Match(null, [id], ct);
        return Results.NoContent();
    }, ct);

    private IQueryable<Opportunity> Mine => Opportunities.Where(o => o.OfferCompanyId == tenant.Id || o.DemandCompanyId == tenant.Id);

    private async Task<int> Used(CancellationToken ct)
    {
        var now = Now;
        var month = PlanningPolicy.Month(now, zone);
        var rows = await Mine.AsNoTracking().Where(o =>
            o.Status == OpportunityStatus.Interested && o.InterestedCompanyId == tenant.Id && o.PickupAt > now ||
            o.Status == OpportunityStatus.Connected ||
            o.Status == OpportunityStatus.Cancelled && o.OfferCompanyId == tenant.Id)
            .Where(o => o.Status == OpportunityStatus.Interested || o.DecidedAt > now.AddDays(-32))
            .Select(o => new { o.Status, o.DecidedAt }).ToListAsync(ct);
        return rows.Count(o => o.Status == OpportunityStatus.Interested || PlanningPolicy.Month(o.DecidedAt!.Value, zone) == month);
    }

    public Task<IResult> Interest(Guid id, CancellationToken ct) => Change(async () =>
    {
        var item = await Mine.SingleOrDefaultAsync(o => o.Id == id, ct);
        if (item == null) return Results.NotFound();
        var status = ConnectionPolicy.Current(item.Status, item.PickupAt, Now);
        if (status == OpportunityStatus.Expired) return Refused("OpportunityExpired");
        if (status != OpportunityStatus.Suggested) return Results.Conflict();
        var plan = await db.Companies.Where(c => c.Id == tenant.Id).Select(c => c.Plan).SingleAsync(ct);
        if (!ConnectionPolicy.CanConnect(plan, await Used(ct))) return Refused("ConnectionLimit");
        item.Status = OpportunityStatus.Interested;
        item.InterestedCompanyId = tenant.Id;
        item.InterestedAt = Now;
        Sign(item);
        Notify(Other(item), "InterestReceived", item);
        return Results.NoContent();
    }, ct);

    public Task<IResult> Respond(Guid id, bool accept, CancellationToken ct) => Change(async () =>
    {
        var item = await Mine.SingleOrDefaultAsync(o => o.Id == id, ct);
        if (item == null) return Results.NotFound();
        var status = ConnectionPolicy.Current(item.Status, item.PickupAt, Now);
        if (status == OpportunityStatus.Expired) return Refused("OpportunityExpired");
        if (status != OpportunityStatus.Interested || item.InterestedCompanyId == tenant.Id) return Results.Conflict();
        item.DecidedAt = Now;
        if (!accept)
        {
            item.Status = OpportunityStatus.Declined;
            Notify(Other(item), "ConnectionDeclined", item);
            return Results.NoContent();
        }
        var plan = await db.Companies.Where(c => c.Id == tenant.Id).Select(c => c.Plan).SingleAsync(ct);
        if (!ConnectionPolicy.CanConnect(plan, await Used(ct))) return Refused("ConnectionLimit");
        var offer = await Offers.SingleAsync(o => o.CompanyId == item.OfferCompanyId && o.Id == item.OfferId, ct);
        var demand = await Demands.SingleAsync(d => d.CompanyId == item.DemandCompanyId && d.Id == item.DemandId, ct);
        if (offer.Status != OfferStatus.Open || demand.Status != DemandStatus.Open ||
            demand.Kg > offer.Kg || demand.CubicMeters > offer.CubicMeters) return Results.Conflict();
        item.Status = OpportunityStatus.Connected;
        Sign(item);
        demand.Status = DemandStatus.Connected;
        offer.Kg -= demand.Kg;
        offer.CubicMeters -= demand.CubicMeters;
        if (offer.Kg <= 0 || offer.CubicMeters <= 0) offer.Status = OfferStatus.Filled;
        await db.SaveChangesAsync(ct);
        await Match([offer.Id], [demand.Id], ct);
        Notify(Other(item), "ConnectionAccepted", item);
        return Results.NoContent();
    }, ct);

    private Guid Other(Opportunity item) => item.OfferCompanyId == tenant.Id ? item.DemandCompanyId : item.OfferCompanyId;

    private void Sign(Opportunity item)
    {
        if (item.OfferCompanyId == tenant.Id) item.OfferUserId = tenant.UserId;
        else item.DemandUserId = tenant.UserId;
    }

    private static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value)!;
    private static string Json<T>(T value) => JsonSerializer.Serialize(value);
}
