using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;
using RouteCast.Domain.Planning;

namespace RouteCast.Api.Planning;

public sealed record Booking(Guid PlanId, Guid VehicleId, Guid DriverId, Period Period, string From, string To);
public sealed record Clash(string Kind, Guid PlanId, string From, string To, DateTimeOffset Departure, DateTimeOffset Arrival, int Units);

public static class Bookings
{
    public static async Task<List<Booking>> BookingsAsync(this RouteCastDbContext db, Guid company, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await (from p in db.Set<PlannedRoute>()
                          join o in db.Set<OptionRecord>() on new { p.CompanyId, Id = p.Approved } equals new { o.CompanyId, Id = (Guid?)o.Id }
                          where p.CompanyId == company && (p.Status == PlanStatus.Scheduled || p.Status == PlanStatus.Alert || p.Status == PlanStatus.InProgress)
                          select new { p.Id, p.VehicleId, p.DriverId, p.Draft, p.Started, o.Departure, o.Arrival }).AsNoTracking().ToListAsync(ct);
        return rows.Select(r =>
        {
            var draft = JsonSerializer.Deserialize<Draft>(r.Draft)!;
            return new Booking(r.Id, r.VehicleId, r.DriverId, Period.Of(r.Departure, r.Arrival, r.Started, now), draft.Origin.Label, draft.Destination.Label);
        }).ToList();
    }

    public static Clash? Clash(this IEnumerable<Booking> all, Guid plan, Guid vehicle, int units, Guid driver, Period wanted)
    {
        var others = all.Where(b => b.PlanId != plan && b.Period.Overlaps(wanted)).OrderBy(b => b.Period.Start).ToArray();
        var driving = others.FirstOrDefault(b => b.DriverId == driver);
        if (driving != null) return Describe("DriverBusy", driving, 1);
        var trucks = others.Where(b => b.VehicleId == vehicle).ToArray();
        return Availability.Fits(wanted, trucks.Select(b => b.Period), units) ? null : Describe("VehicleBusy", trucks[0], units);
    }

    private static Clash Describe(string kind, Booking b, int units) => new(kind, b.PlanId, b.From, b.To, b.Period.Start, b.Period.End, units);
}
