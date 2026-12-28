using RouteCast.Domain.Risk;

namespace RouteCast.Api.Fleet;

public sealed class VehicleType
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Category { get; set; } = "";
    public VehicleBodyType Body { get; set; }
    public int HeightCm { get; set; }
    public decimal AverageSpeedKph { get; set; }
}

public sealed class Vehicle
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TypeId { get; set; }
    public int? WidthCm { get; set; }
    public int? LengthCm { get; set; }
    public int? TareKg { get; set; }
    public int? GrossKg { get; set; }
    public bool? High { get; set; }
    public VehicleType Type { get; set; } = null!;
    public string Plate { get; set; } = "";
    public decimal CapacityKg { get; set; }
    public decimal CapacityCubicMeters { get; set; }
    public bool Refrigerated { get; set; }
    public int Units { get; set; } = 1;
    public bool Active { get; set; } = true;
}

public record VehicleLink(Guid Id, long Version, DateTimeOffset? Departure);

public interface IRouteLinks
{
    Task<List<VehicleLink>> ScheduledAsync(Guid company, Guid vehicle, CancellationToken ct);
}
