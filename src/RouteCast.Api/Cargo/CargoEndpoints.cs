using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Cargo;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CargoInput(string Name, [property: JsonRequired] CargoCategory Category, CargoRiskProfile? Profile = null);

public static class CargoEndpoints
{
    public static void MapCargo(this RouteGroupBuilder managers)
    {
        var group = managers.MapGroup("/cargo");
        group.MapGet("/defaults", () => Enum.GetValues<CargoCategory>()
            .Select(category => new { category, profile = Registration.Defaults(category) }));
        group.MapGet("/", (Tenant tenant, RouteCastDbContext db, CancellationToken ct) =>
            db.CargoTypes.AsNoTracking().Where(c => c.CompanyId == tenant.Id).OrderBy(c => c.Name)
                .Select(c => new { c.Id, c.Name, c.Category, c.Profile }).ToListAsync(ct));
        group.MapPost("/", (CargoInput input, Tenant tenant, RouteCastDbContext db, CancellationToken ct) =>
            Save(null, input, tenant, db, ct));
        group.MapPut("/{id:guid}", (Guid id, CargoInput input, Tenant tenant, RouteCastDbContext db, CancellationToken ct) =>
            Save(id, input, tenant, db, ct));
    }

    private static async Task<IResult> Save(Guid? id, CargoInput input, Tenant tenant, RouteCastDbContext db,
        CancellationToken ct)
    {
        if (input.Name?.Trim().Length is not (> 0 and <= 100) || !Enum.IsDefined(input.Category)) return Results.BadRequest();
        var profile = input.Profile ?? Registration.Defaults(input.Category);
        if (!profile.IsValid()) return Results.BadRequest();
        var item = id == null ? new CargoType { CompanyId = tenant.Id, Profile = profile }
            : await db.CargoTypes.SingleOrDefaultAsync(c => c.CompanyId == tenant.Id && c.Id == id, ct);
        if (item == null) return Results.NotFound();
        item.Name = input.Name.Trim();
        item.Profile = profile;
        item.Category = input.Category;
        if (id == null) db.CargoTypes.Add(item);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { item.Id, item.Name, item.Category, item.Profile });
    }
}
