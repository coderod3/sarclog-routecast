using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Routing;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Planning;

public enum ReportKind { Help, Stopped, Breakdown, Resumed }

public class DriverReport : TenantRecord
{
    public Guid PlanId { get; set; }
    public Guid UserId { get; set; }
    public ReportKind Kind { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset Received { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? AccuracyMeters { get; set; }
    public DateTimeOffset? LocatedAt { get; set; }
    public string? Place { get; set; }
    public string? Note { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ReportForm([property: JsonRequired] Guid Id, [property: JsonRequired] ReportKind Kind, [property: JsonRequired] DateTimeOffset At,
    double? Latitude = null, double? Longitude = null, double? AccuracyMeters = null, DateTimeOffset? LocatedAt = null, string? Note = null)
{
    internal bool Valid => Id != Guid.Empty && Enum.IsDefined(Kind) && Latitude.HasValue == Longitude.HasValue &&
        Latitude is null or (>= -90 and <= 90) && Longitude is null or (>= -180 and <= 180) &&
        AccuracyMeters is null or (>= 0 and <= 1_000_000) && Note is null or { Length: <= 300 };
}

public sealed partial class Planner
{
    private const int ReportsPerTrip = 60;

    private DateTimeOffset Happened(DateTimeOffset? at) =>
        at?.ToUniversalTime() is { } time && time <= Now && time > Now.AddDays(-1) ? time : Now;

    internal async Task<IResult> Report(Guid id, ReportForm input, CancellationToken ct)
    {
        if (!input.Valid) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Companies.FromSqlInterpolated(
            $"""SELECT * FROM "Companies" WHERE "Id" = {CompanyId} FOR UPDATE""").SingleAsync(ct);
        var plan = await Assigned().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null) return Results.NotFound();
        if (await Rows<DriverReport>().AnyAsync(r => r.Id == input.Id, ct)) return Results.NoContent();
        var at = Happened(input.At);
        if (plan.Started == null || at > plan.Finished) return Results.Conflict();
        if (await Rows<DriverReport>().CountAsync(r => r.PlanId == id, ct) >= ReportsPerTrip) return Results.Conflict();
        var report = Add(new DriverReport
        {
            Id = input.Id,
            PlanId = id,
            UserId = tenant.UserId,
            Kind = input.Kind,
            At = at,
            Received = Now,
            Latitude = input.Latitude,
            Longitude = input.Longitude,
            AccuracyMeters = input.AccuracyMeters,
            LocatedAt = input.LocatedAt?.ToUniversalTime() is { } located ? located < Now ? located : Now : null,
            Place = input.Latitude == null ? null : Localities.Near(new Position(input.Latitude.Value, input.Longitude!.Value)),
            Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim()
        });
        foreach (var delivery in await Managers(plan, "Driver" + input.Kind, ct, report.Id.ToString("N")))
        {
            delivery.Place = report.Place;
            delivery.Condition = report.Note;
            delivery.Entry = at;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Announce();
        return Results.NoContent();
    }

    internal async Task<IResult> Reports(Guid id, CancellationToken ct)
    {
        if (!await Rows<PlannedRoute>().AnyAsync(p => p.Id == id, ct)) return Results.NotFound();
        return Results.Ok(await (from r in Rows<DriverReport>()
                                 join u in db.Users on r.UserId equals u.Id
                                 where r.PlanId == id
                                 orderby r.At descending
                                 select new { r.Id, r.Kind, r.At, r.Received, r.Latitude, r.Longitude, r.AccuracyMeters, r.LocatedAt, r.Place, r.Note, driver = u.Name })
            .AsNoTracking().ToListAsync(ct));
    }
}
