using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RouteCast.Api.Accounts;
using RouteCast.Api.Cargo;
using RouteCast.Api.Fleet;
using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Connections;

public class CapacityOffer : TenantRecord
{
    public Guid? PlanId { get; set; }
    public Guid? OptionId { get; set; }
    public Guid VehicleId { get; set; }
    public OfferKind Kind { get; set; }
    public OfferStatus Status { get; set; }
    public string OriginLabel { get; set; } = "";
    public string DestinationLabel { get; set; } = "";
    public DateTimeOffset Departure { get; set; }
    public DateTimeOffset Arrival { get; set; }
    public decimal Kg { get; set; }
    public decimal CubicMeters { get; set; }
    public bool Refrigerated { get; set; }
    public VehicleBodyType Body { get; set; }
    public bool High { get; set; }
    public LineString Path { get; set; } = null!;
    public string? Itinerary { get; set; }
    public string? Evidence { get; set; }
    public DateTimeOffset? Checked { get; set; }
    public DateTimeOffset Created { get; set; }
}

public class TransportDemand : TenantRecord
{
    public Guid CargoId { get; set; }
    public DemandStatus Status { get; set; }
    public string OriginLabel { get; set; } = "";
    public string DestinationLabel { get; set; } = "";
    public Point Origin { get; set; } = null!;
    public Point Destination { get; set; } = null!;
    public DateTimeOffset PickupFrom { get; set; }
    public DateTimeOffset PickupUntil { get; set; }
    public decimal Kg { get; set; }
    public decimal CubicMeters { get; set; }
    public DateTimeOffset Created { get; set; }
}

public class Opportunity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OfferCompanyId { get; set; }
    public Guid OfferId { get; set; }
    public Guid DemandCompanyId { get; set; }
    public Guid DemandId { get; set; }
    public OpportunityStatus Status { get; set; }
    public DateTimeOffset PickupAt { get; set; }
    public double DetourMeters { get; set; }
    public decimal Utilization { get; set; }
    public decimal RiskIndex { get; set; }
    public RiskLevel Level { get; set; }
    public decimal Score { get; set; }
    public Guid? InterestedCompanyId { get; set; }
    public Guid? OfferUserId { get; set; }
    public Guid? DemandUserId { get; set; }
    public DateTimeOffset? InterestedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public DateTimeOffset Created { get; set; }
}

internal static class ConnectionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.HasPostgresExtension("postgis");
        var offer = model.Entity<CapacityOffer>();
        offer.HasKey(x => new { x.CompanyId, x.Id });
        offer.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        offer.HasOne<PlannedRoute>().WithMany().HasForeignKey(x => new { x.CompanyId, x.PlanId }).OnDelete(DeleteBehavior.Restrict);
        offer.HasOne<Vehicle>().WithMany().HasForeignKey(x => new { x.CompanyId, x.VehicleId }).OnDelete(DeleteBehavior.Restrict);
        offer.Property(x => x.Path).HasColumnType("geography (LineStringM, 4326)");
        offer.Property(x => x.Evidence).HasColumnType("jsonb");
        offer.HasIndex(x => x.Path).HasMethod("gist");
        offer.HasIndex(x => new { x.Status, x.Departure });
        offer.HasIndex(x => new { x.CompanyId, x.PlanId, x.Kind }).IsUnique().HasFilter("\"Status\" <> 2");

        var demand = model.Entity<TransportDemand>();
        demand.HasKey(x => new { x.CompanyId, x.Id });
        demand.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        demand.HasOne<CargoType>().WithMany().HasForeignKey(x => new { x.CompanyId, x.CargoId }).OnDelete(DeleteBehavior.Restrict);
        demand.Property(x => x.Origin).HasColumnType("geography (Point, 4326)");
        demand.Property(x => x.Destination).HasColumnType("geography (Point, 4326)");
        demand.HasIndex(x => new { x.Status, x.PickupUntil });

        var opportunity = model.Entity<Opportunity>();
        opportunity.HasOne<CapacityOffer>().WithMany().HasForeignKey(x => new { x.OfferCompanyId, x.OfferId }).OnDelete(DeleteBehavior.Restrict);
        opportunity.HasOne<TransportDemand>().WithMany().HasForeignKey(x => new { x.DemandCompanyId, x.DemandId }).OnDelete(DeleteBehavior.Restrict);
        opportunity.HasIndex(x => new { x.OfferId, x.DemandId }).IsUnique();
        opportunity.HasIndex(x => new { x.OfferCompanyId, x.Status });
        opportunity.HasIndex(x => new { x.DemandCompanyId, x.Status });
        model.Entity<Work>().HasOne<Opportunity>().WithMany().HasForeignKey(x => x.OpportunityId).OnDelete(DeleteBehavior.Restrict);
    }
}
