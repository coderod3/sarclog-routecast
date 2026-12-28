using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Api.Cargo;
using RouteCast.Api.Data;
using RouteCast.Api.Planning;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Fleet;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VehicleInput(string Plate, string Category, [property: JsonRequired] VehicleBodyType Body, int HeightCm,
    decimal AverageSpeedKph, decimal CapacityKg, decimal CapacityCubicMeters, [property: JsonRequired] bool Refrigerated, int Units = 1);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TripParameters(Guid CargoId, int WidthCm, int LengthCm, int GrossWeightKg,
    int CurrentWeightKg, [property: JsonRequired] bool HighVehicle, [property: JsonRequired] Position Origin, [property: JsonRequired] Position Destination,
    DateTimeOffset Planned, [property: JsonRequired] bool WithStops);

public static class FleetEndpoints
{
    public static void MapFleet(this RouteGroupBuilder managers)
    {
        var group = managers.MapGroup("/vehicles");
        group.MapGet("/", (Tenant tenant, RouteCastDbContext db, CancellationToken ct) =>
            db.Vehicles.AsNoTracking().Where(v => v.CompanyId == tenant.Id)
                .OrderBy(v => v.Type.Category).ThenBy(v => v.Plate).Select(v => new
                {
                    v.Id,
                    v.Plate,
                    v.Type.Category,
                    v.Type.Body,
                    v.Type.HeightCm,
                    v.Type.AverageSpeedKph,
                    v.CapacityKg,
                    v.CapacityCubicMeters,
                    v.Refrigerated,
                    v.Active,
                    v.Units,
                    v.WidthCm,
                    v.LengthCm,
                    v.TareKg,
                    v.GrossKg,
                    v.High
                }).ToListAsync(ct));
        group.MapPost("/", (VehicleInput input, Tenant tenant, RouteCastDbContext db, TimeProvider clock, CancellationToken ct) =>
            Save(null, input, tenant, db, clock, ct));
        group.MapPut("/{id:guid}", (Guid id, VehicleInput input, Tenant tenant, RouteCastDbContext db, TimeProvider clock, CancellationToken ct) =>
            Save(id, input, tenant, db, clock, ct));
        group.MapDelete("/{id:guid}", Deactivate);
        group.MapPost("/{id:guid}/analysis-input", MapInput);
    }

    private static async Task<IResult> Save(Guid? id, VehicleInput input, Tenant tenant, RouteCastDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var plate = Registration.Plate(input.Plate);
        if (plate == null || !Enum.IsDefined(input.Body) || input.Category?.Trim().Length is not (> 0 and <= 80)
            || input.HeightCm is <= 0 or > 1000 || input.AverageSpeedKph is <= 0 or > 300 ||
            input.CapacityKg is <= 0 or > 1000000 || input.CapacityCubicMeters is <= 0 or > 10000 ||
            input.Units is < 1 or > 500)
            return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockCompany(tenant, ct);
        var vehicle = id == null ? new Vehicle { CompanyId = tenant.Id, Type = new() { CompanyId = tenant.Id } }
            : await db.Vehicles.Include(v => v.Type).SingleOrDefaultAsync(v => v.CompanyId == tenant.Id && v.Id == id, ct);
        if (vehicle == null) return Results.NotFound();
        if (input.Units < vehicle.Units)
        {
            var trips = (await db.BookingsAsync(tenant.Id, clock.GetUtcNow(), ct)).Where(b => b.VehicleId == id).Select(b => b.Period).ToArray();
            int used = trips.Select(t => Availability.Peak(t, trips)).DefaultIfEmpty(0).Max();
            if (used > input.Units) return Results.Conflict(new { error = "UnitsInUse", used });
        }
        vehicle.Units = input.Units;
        vehicle.Plate = plate;
        vehicle.CapacityKg = input.CapacityKg;
        vehicle.CapacityCubicMeters = input.CapacityCubicMeters;
        vehicle.Refrigerated = input.Refrigerated;
        vehicle.Type.Category = input.Category.Trim();
        vehicle.Type.Body = input.Body;
        vehicle.Type.HeightCm = input.HeightCm;
        vehicle.Type.AverageSpeedKph = input.AverageSpeedKph;
        if (id == null) db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { vehicle.Id, vehicle.Plate, vehicle.Active });
    }

    private static async Task<IResult> Deactivate(Guid id, Tenant tenant, RouteCastDbContext db,
        IRouteLinks links, string? confirmation, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockCompany(tenant, ct);
        var vehicle = await db.Vehicles.SingleOrDefaultAsync(v => v.CompanyId == tenant.Id && v.Id == id, ct);
        if (vehicle == null) return Results.NotFound();
        var scheduled = await links.ScheduledAsync(tenant.Id, id, ct);
        var version = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(scheduled)));
        if (scheduled.Count != 0 && confirmation != version)
            return Results.Conflict(new { scheduled, confirmation = version });
        vehicle.Active = false;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { vehicle.Active, linksChecked = true });
    }

    private static async Task<IResult> MapInput(Guid id, TripParameters trip, Tenant tenant, RouteCastDbContext db,
        CancellationToken ct)
    {
        var vehicle = await db.Vehicles.Include(v => v.Type).SingleOrDefaultAsync(v =>
            v.CompanyId == tenant.Id && v.Id == id && v.Active, ct);
        var cargo = await db.CargoTypes.SingleOrDefaultAsync(c => c.CompanyId == tenant.Id && c.Id == trip.CargoId, ct);
        if (vehicle == null || cargo == null) return Results.NotFound();
        if (trip.Planned.Year is < 2 or > 9998 || Math.Abs(trip.Origin.Latitude) > 89 ||
            Math.Abs(trip.Destination.Latitude) > 89 || Math.Abs(trip.Origin.Longitude) > 180 ||
            Math.Abs(trip.Destination.Longitude) > 180 || RouteSegmenter.Distance(trip.Origin, trip.Destination) < 1 ||
            trip.WidthCm is <= 0 or > 1000 || trip.LengthCm is <= 0 or > 10000 || trip.GrossWeightKg > 1000000 ||
            trip.CurrentWeightKg <= 0 || trip.GrossWeightKg < trip.CurrentWeightKg) return Results.BadRequest();
        var company = await db.Companies.SingleAsync(c => c.Id == tenant.Id, ct);
        return Results.Ok(new AnalysisInput(trip.Origin, trip.Destination,
            new(vehicle.Type.HeightCm, trip.WidthCm, trip.LengthCm, trip.GrossWeightKg, trip.CurrentWeightKg),
            new(vehicle.Type.Body, trip.HighVehicle), cargo.Profile, trip.Planned, trip.WithStops,
            Meal: company.Meal, DailyHours: company.DailyHours));
    }
}
