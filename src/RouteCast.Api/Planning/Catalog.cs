using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Fleet;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Providers;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Planning;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record PlanForm(Place Origin, Place Destination, Guid VehicleId, Guid CargoId, Guid DriverId,
    decimal LoadKg, decimal? VolumeM3, [property: JsonRequired] bool WithStops, DateTimeOffset Target,
    int WindowHours = 6, Place[]? Via = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Dimensions(int WidthCm, int LengthCm, int HeightCm, int TareKg, int GrossKg, [property: JsonRequired] bool High);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record JourneyRules([property: JsonRequired] int DailyHours, [property: JsonRequired] bool Meal);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ContactForm(string? Phone);

public sealed partial class Planner
{
    internal async Task<IResult> Catalog(IApiQuota quota, IConfiguration config, CancellationToken ct)
    {
        var company = await db.Companies.SingleAsync(x => x.Id == CompanyId, ct);
        var self = await db.Users.Where(u => u.Id == tenant.UserId).Select(u => u.Name).SingleAsync(ct);
        var month = Domain.Planning.PlanningPolicy.Month(Now, zone);
        var usage = Rows<MonthlyUsage>().Where(x => x.Month == month);
        var search = await quota.ReadAsync(ApiService.Search, ct);
        var routing = await quota.ReadAsync(ApiService.Routing, ct);
        var weather = await quota.ReadAsync(ApiService.Weather, ct);
        return Results.Ok(new
        {
            scope = $"{CompanyId:N}.{tenant.UserId:N}",
            company = company.Name,
            company.Phone,
            self,
            company.Plan,
            company.Kind,
            company.DailyHours,
            company.Meal,
            company.LeadMinutes,
            ready = engine.Ready,
            ai = TravelSummary.Enabled(config),
            calls = new
            {
                search = search.Requests,
                routing = routing.Requests,
                weather = weather.Records,
                weatherLimit = quota.Limit(ApiService.Weather).Records,
                quota.ResetUtc
            },
            used = await usage.CountAsync(ct),
            vehicles = await db.Vehicles.Where(x => x.CompanyId == CompanyId && x.Active)
                .OrderBy(x => x.Type.Category).ThenBy(x => x.Plate).Select(x => new
                {
                    x.Id,
                    x.Plate,
                    x.Type.Category,
                    x.Refrigerated,
                    x.Type.Body,
                    x.Type.HeightCm,
                    x.CapacityKg,
                    x.CapacityCubicMeters,
                    x.WidthCm,
                    x.LengthCm,
                    x.TareKg,
                    x.GrossKg,
                    x.High,
                    x.Units
                }).ToListAsync(ct),
            cargo = await db.CargoTypes.Where(x => x.CompanyId == CompanyId)
                .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Category }).ToListAsync(ct),
            drivers = await db.Memberships.Where(x => x.CompanyId == CompanyId && x.Active && x.Confirmed &&
                (x.User.Role == UserRole.Driver || company.Kind == AccountKind.Independent && x.User.Role == UserRole.Manager))
                .OrderBy(x => x.User.Name).Select(x => new { id = x.UserId, x.User.Name, x.Phone }).ToListAsync(ct)
        });
    }

    internal async Task<IResult> Journey(JourneyRules input, CancellationToken ct)
    {
        if (input.DailyHours is < 6 or > 12) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        company.DailyHours = input.DailyHours;
        company.Meal = input.Meal;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    internal async Task<IResult> Contact(ContactForm input, CancellationToken ct)
    {
        if (!Registration.Phone(input.Phone, out var phone)) return Results.BadRequest();
        await db.Companies.Where(x => x.Id == CompanyId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Phone, phone), ct);
        return Results.NoContent();
    }

    internal async Task<IResult> Technical(Guid id, Dimensions input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockCompany(tenant, ct);
        var vehicle = await db.Vehicles.Include(x => x.Type).SingleOrDefaultAsync(x =>
            x.CompanyId == CompanyId && x.Id == id && x.Active, ct);
        if (vehicle == null) return Results.NotFound();
        if (input.WidthCm is <= 0 or > 1000 || input.HeightCm is <= 0 or > 1000 ||
            input.LengthCm is <= 0 or > 10000 || input.TareKg <= 0 || input.GrossKg > 1000000 ||
            input.GrossKg < input.TareKg + vehicle.CapacityKg) return Results.BadRequest();
        vehicle.Type.HeightCm = input.HeightCm;
        vehicle.WidthCm = input.WidthCm;
        vehicle.LengthCm = input.LengthCm;
        vehicle.TareKg = input.TareKg;
        vehicle.GrossKg = input.GrossKg;
        vehicle.High = input.High;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    public static Draft? BuildDraft(PlanForm form, Vehicle vehicle)
    {
        if (form.WindowHours is < 0 or > 6 || vehicle.Id != form.VehicleId || !vehicle.Active || vehicle.TareKg is not > 0 ||
            vehicle.WidthCm == null || vehicle.LengthCm == null || vehicle.High == null || vehicle.GrossKg == null ||
            form.LoadKg <= 0 || form.LoadKg > vehicle.CapacityKg || form.VolumeM3 is <= 0 ||
            form.VolumeM3 > vehicle.CapacityCubicMeters || form.LoadKg > vehicle.GrossKg - vehicle.TareKg) return null;
        return new(form.Origin, form.Destination, vehicle.Id, form.CargoId, form.DriverId, form.LoadKg,
            vehicle.WidthCm.Value, vehicle.LengthCm.Value, vehicle.GrossKg.Value,
            vehicle.TareKg.Value + (int)decimal.Ceiling(form.LoadKg), vehicle.High.Value, form.WithStops,
            form.Target, form.VolumeM3, form.WindowHours, form.Via);
    }

    internal async Task<IResult> Submit(PlanForm form, Guid? id, long? version, CancellationToken ct)
    {
        if (form.Origin?.Valid != true || form.Destination?.Valid != true)
            return Results.BadRequest(new { error = "InvalidPlace" });
        var meters = RouteSegmenter.Distance(form.Origin.Point, form.Destination.Point);
        if (meters < 1) return Results.BadRequest(new { error = "SamePlace" });

        if ((form.Target - Now).Duration() > TimeSpan.FromDays(365))
            return Results.BadRequest(new { error = "InvalidDate" });
        if (!engine.Ready) return Results.StatusCode(503);
        if (form.DriverId == Guid.Empty)
        {
            var driverId = await db.Memberships.Where(x => x.CompanyId == CompanyId && x.Active && x.Confirmed &&
                (x.User.Role == UserRole.Driver || x.Company.Kind == AccountKind.Independent)).OrderBy(x => x.UserId).Select(x => x.UserId).FirstOrDefaultAsync(ct);
            if (driverId == Guid.Empty) return Results.BadRequest(new { error = "NoDriver" });
            form = form with { DriverId = driverId };
        }
        var vehicle = await db.Vehicles.AsNoTracking().SingleOrDefaultAsync(v => v.CompanyId == CompanyId &&
            v.Id == form.VehicleId && v.Active, ct);
        if (vehicle == null) return Results.NotFound();
        var draft = BuildDraft(form, vehicle);
        return draft == null ? Results.BadRequest() : await Save(id, version ?? 0, draft, ct);
    }

    internal async Task<IResult> Resume(Guid id, CancellationToken ct)
    {
        var plan = await Rows<PlannedRoute>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null || !Editable(plan)) return Results.NotFound();
        return Results.Ok(new { plan.Id, plan.Version, draft = Read<Draft>(plan.Draft) });
    }

    internal async Task<IResult> Recent(int page, PlanStatus[] status, CancellationToken ct)
    {
        if (page is < 1 or > 100000) return Results.BadRequest();
        var rows = Rows<PlannedRoute>().AsNoTracking();
        if (status.Length > 0) rows = rows.Where(p => status.Contains(p.Status));
        var plans = await rows.OrderByDescending(p => p.Departure ?? p.Target).ThenBy(p => p.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync(ct);
        return Results.Ok(plans.Select(p => new
        {
            p.Id,
            p.Status,
            p.Target,
            p.Departure,
            p.Version,
            p.Approved,
            p.Latest,
            p.Level,
            p.Failure,
            p.AlertReason,
            p.Stale,
            p.Due,
            p.Started,
            p.Finished,
            shared = p.SharedStamp != null,
            draft = Read<Draft>(p.Draft)
        }));
    }
}
