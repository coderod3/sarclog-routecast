using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Api.Data;
using RouteCast.Api.Fleet;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Notifications;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Planning;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Place(string Label, [property: JsonRequired] double Latitude, [property: JsonRequired] double Longitude)
{
    internal Position Point => new(Latitude, Longitude);
    internal bool Valid => Label?.Trim().Length is > 0 and <= 150 && Math.Abs(Latitude) <= 89 && Math.Abs(Longitude) <= 180;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Draft(Place Origin, Place Destination, Guid VehicleId, Guid CargoId, Guid DriverId,
    decimal LoadKg, int WidthCm, int LengthCm, int GrossWeightKg, int CurrentWeightKg,
    [property: JsonRequired] bool HighVehicle, [property: JsonRequired] bool WithStops,
    DateTimeOffset Target, decimal? VolumeM3 = null, int WindowHours = 6, Place[]? Via = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Decision(long Version, Guid OptionId, bool Available, bool Rested, bool AcceptCritical = false);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Calculation(long Version, Guid Key);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Reschedule(long Version, Guid Key, DateTimeOffset Target, bool Available, bool Rested, bool AcceptCritical = false);

public sealed partial class Planner(RouteCastDbContext db, Tenant tenant, IAnalysisEngine engine, AnalysisArchive archive,
    TimeProvider clock, TimeZoneInfo zone, OperationSettings settings, INotificationTransport transport, Connections.ConnectionService connections,
    JobQueue queue)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private Guid CompanyId => tenant.Id;
    private IQueryable<T> Rows<T>() where T : TenantRecord => db.Set<T>().Where(x => x.CompanyId == CompanyId);
    private T Add<T>(T item) where T : TenantRecord
    {
        item.CompanyId = CompanyId;
        db.Set<T>().Add(item);
        return item;
    }
    private static string Json<T>(T value) => JsonSerializer.Serialize(value);
    private static T Read<T>(string value) => JsonSerializer.Deserialize<T>(value)!;
    private async Task<Clash?> Busy(PlannedRoute plan, DateTimeOffset departure, DateTimeOffset arrival, CancellationToken ct)
    {
        int units = await db.Vehicles.Where(v => v.CompanyId == CompanyId && v.Id == plan.VehicleId).Select(v => v.Units).SingleAsync(ct);
        return (await db.BookingsAsync(CompanyId, Now, ct)).Clash(plan.Id, plan.VehicleId, units, plan.DriverId, new(departure, arrival));
    }
    private static IResult Refuse(Clash clash) => Results.Conflict(new { error = clash.Kind, clash });
    private static bool Editable(PlannedRoute plan) => plan.Status is PlanStatus.Draft or PlanStatus.Analyzed;

    private sealed record Snapshot(Draft Draft, AnalysisInput Input, decimal CapacityKg, decimal CapacityM3,
        bool Refrigerated, decimal SpeedKph, CargoCategory Category, string VehicleCategory);

    private async Task<Snapshot?> Resolve(Draft d, Company company, CancellationToken ct)
    {
        if (d.Via?.Any(p => p?.Valid != true) == true || d.WindowHours is < 0 or > 6 || d.Origin?.Valid != true || d.Destination?.Valid != true || d.Target.Year is < 2 or > 9998 ||
            (d.Target - Now).Duration() > TimeSpan.FromDays(365) ||
            RouteSegmenter.Distance(d.Origin.Point, d.Destination.Point) < 1 ||
            d.LoadKg <= 0 || d.VolumeM3 is <= 0 || d.WidthCm is <= 0 or > 1000 ||
            d.LengthCm is <= 0 or > 10000 || d.CurrentWeightKg <= d.LoadKg ||
            d.GrossWeightKg < d.CurrentWeightKg || d.GrossWeightKg > 1000000) return null;
        var vehicle = await db.Vehicles.Include(v => v.Type).AsNoTracking().SingleOrDefaultAsync(v =>
            v.CompanyId == CompanyId && v.Id == d.VehicleId && v.Active, ct);
        var cargo = await db.CargoTypes.AsNoTracking().SingleOrDefaultAsync(c =>
            c.CompanyId == CompanyId && c.Id == d.CargoId, ct);
        bool independent = company.Kind == AccountKind.Independent;
        if (vehicle == null || cargo == null || d.LoadKg > vehicle.CapacityKg || d.VolumeM3 > vehicle.CapacityCubicMeters ||
            !await db.Memberships.AnyAsync(m => m.CompanyId == CompanyId && m.UserId == d.DriverId && m.Active &&
                m.Confirmed && (m.User.Role == UserRole.Driver || independent && m.User.Role == UserRole.Manager), ct))
            return null;
        if (vehicle.TareKg != null && (vehicle.WidthCm != d.WidthCm || vehicle.LengthCm != d.LengthCm ||
            vehicle.High != d.HighVehicle || vehicle.GrossKg != d.GrossWeightKg ||
            vehicle.TareKg + decimal.Ceiling(d.LoadKg) != d.CurrentWeightKg)) return null;
        var input = new AnalysisInput(d.Origin.Point, d.Destination.Point,
            new(vehicle.Type.HeightCm, d.WidthCm, d.LengthCm, d.GrossWeightKg, d.CurrentWeightKg),
            new(vehicle.Type.Body, d.HighVehicle), cargo.Profile, d.Target, d.WithStops,
            Meal: company.Meal, DailyHours: company.DailyHours, WindowHours: d.WindowHours, Via: d.Via?.Select(p => p.Point).ToArray());
        return new(d, input, vehicle.CapacityKg, vehicle.CapacityCubicMeters, vehicle.Refrigerated,
            vehicle.Type.AverageSpeedKph, cargo.Category, vehicle.Type.Category);
    }

    public async Task<IResult> Save(Guid? id, long version, Draft draft, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        var plan = id == null ? Add(new PlannedRoute()) : await Rows<PlannedRoute>().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (plan == null) return Results.NotFound();
        if (id != null && (!Editable(plan) || plan.Version != version)) return Results.Conflict();
        draft = draft with { Target = draft.Target.ToUniversalTime() };
        if (await Resolve(draft, company, ct) == null)
            return Results.BadRequest(new { error = "Verifique locais, horário, motorista, carga, capacidade, dimensões e pesos." });
        if (id != null)
        {
            await CancelWork(plan, ct);
            plan.Version++;
            await Rows<AnalysisOperation>().Where(x => x.PlanId == plan.Id && x.State == "Pending")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "Superseded").SetProperty(x => x.Reserved, false), ct);
        }
        plan.VehicleId = draft.VehicleId;
        plan.DriverId = draft.DriverId;
        plan.CargoId = draft.CargoId;
        plan.Draft = Json(draft);
        plan.Target = draft.Target;
        plan.Status = PlanStatus.Draft;
        plan.Latest = null;
        plan.Level = null;
        plan.Failure = plan.Intent = null;
        plan.Due = null;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { plan.Id, plan.Version });
    }
}
