using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Fleet;
using RouteCast.Api.Cargo;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Planning;

namespace RouteCast.Api.Planning;

public abstract class TenantRecord
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
}

public class PlannedRoute : TenantRecord
{
    public Guid VehicleId { get; set; }
    public Guid CargoId { get; set; }
    public Guid DriverId { get; set; }
    public string Draft { get; set; } = "";
    public DateTimeOffset Target { get; set; }
    public DateTimeOffset? Departure { get; set; }
    public PlanStatus Status { get; set; }
    public long Version { get; set; } = 1;
    public Guid? SharedStamp { get; set; }
    public DateTimeOffset? Opened { get; set; }
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset? Finished { get; set; }
    public string? AlertReason { get; set; }
    public bool Stale { get; set; }
    public Guid? Latest { get; set; }
    public Guid? Approved { get; set; }
    public RiskLevel? Level { get; set; }
    public string? Failure { get; set; }
    public DateTimeOffset? Due { get; set; }
    public string? Intent { get; set; }
}

public class AnalysisOperation : TenantRecord
{
    public Guid PlanId { get; set; }
    public Guid Key { get; set; }
    public Guid Lease { get; set; }
    public long Version { get; set; }
    public DateTimeOffset Expires { get; set; }
    public int Month { get; set; }
    public bool Reserved { get; set; }
    public string State { get; set; } = "Pending";
    public Guid? Result { get; set; }
    public string Request { get; set; } = "";
}

public class MonthlyUsage : TenantRecord
{
    public Guid PlanId { get; set; }
    public int Month { get; set; }
    public bool Excess { get; set; }
    public DateTimeOffset? Billed { get; set; }
}

public class RiskAnalysis : TenantRecord
{
    public Guid PlanId { get; set; }
    public long Version { get; set; }
    public DateTimeOffset Created { get; set; }
    public string Snapshot { get; set; } = "";
    public string Policy { get; set; } = "";
    public string Algorithm { get; set; } = "hybrid-v1/DB002-004";
    public string? Report { get; set; }
}

public class RouteAlternative : TenantRecord
{
    public Guid AnalysisId { get; set; }
    public int Ordinal { get; set; }
    public string Geometry { get; set; } = "";
    public string Digest { get; set; } = "";
    public bool Blocked { get; set; }
    public bool BeyondSevenDays { get; set; }
}

public class RouteSegment : TenantRecord
{
    public Guid AlternativeId { get; set; }
    public int Ordinal { get; set; }
    public double Meters { get; set; }
    public TimeSpan Driving { get; set; }
    public string Points { get; set; } = "";
}

public class OptionRecord : TenantRecord
{
    public Guid AlternativeId { get; set; }
    public DateTimeOffset Departure { get; set; }
    public DateTimeOffset Arrival { get; set; }
    public TimeSpan Shift { get; set; }
    public bool Comparable { get; set; }
    public bool Recommended { get; set; }
    public bool Feasible { get; set; }
    public decimal? RiskIndex { get; set; }
    public RiskLevel? Level { get; set; }
    public bool BeyondHorizon { get; set; }
    public bool OfficialCoverage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Metrics { get; set; }
}

public class PlannedStop : TenantRecord
{
    public Guid OptionId { get; set; }
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public string Activity { get; set; } = "";
    public int Segment { get; set; }
}

public class SegmentAssessment : TenantRecord
{
    public Guid OptionId { get; set; }
    public Guid SegmentId { get; set; }
    public RiskLevel? Level { get; set; }
    public TimeSpan Covered { get; set; }
    public string Road { get; set; } = "";
}

public class ForecastEvidence : TenantRecord
{
    public Guid AssessmentId { get; set; }
    public Guid? ForecastId { get; set; }
    public Guid? AlternateId { get; set; }
    public DateTimeOffset Start { get; set; }
    public string Sample { get; set; } = "";
    public string Observation { get; set; } = "";
}

public class PlanEvent : TenantRecord
{
    public Guid PlanId { get; set; }
    public bool SystemActor { get; set; }
    public Guid Actor { get; set; }
    public Guid? OptionId { get; set; }
    public DateTimeOffset At { get; set; }
    public long Version { get; set; }
    public string Action { get; set; } = "";
    public bool CriticalAccepted { get; set; }
    public bool Rested { get; set; }
    public bool Available { get; set; }
}

internal static class PlanningModel
{
    public static void Configure(ModelBuilder model)
    {
        OperationsModel.Configure(model);
        void Table<T>() where T : TenantRecord
        {
            var row = model.Entity<T>();
            row.HasKey(x => new { x.CompanyId, x.Id });
            row.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        }
        void Link<T, TParent>(string field) where T : TenantRecord where TParent : class =>
            model.Entity<T>().HasOne<TParent>().WithMany().HasForeignKey("CompanyId", field).OnDelete(DeleteBehavior.Restrict);
        Table<PlannedRoute>();
        Table<AnalysisOperation>();
        Table<MonthlyUsage>();
        Table<RiskAnalysis>();
        Table<RouteAlternative>();
        Table<RouteSegment>();
        Table<OptionRecord>();
        Table<PlannedStop>();
        Table<SegmentAssessment>();
        Table<ForecastEvidence>();
        Table<PlanEvent>();
        Table<DriverReport>();
        Link<PlannedRoute, Vehicle>("VehicleId");
        Link<PlannedRoute, CargoType>("CargoId");
        model.Entity<Membership>().HasAlternateKey(m => new { m.CompanyId, m.UserId });
        model.Entity<PlannedRoute>().HasOne<Membership>().WithMany().HasForeignKey(p => new { p.CompanyId, p.DriverId })
            .HasPrincipalKey(m => new { m.CompanyId, m.UserId }).OnDelete(DeleteBehavior.Restrict);
        Link<AnalysisOperation, PlannedRoute>("PlanId");
        Link<MonthlyUsage, PlannedRoute>("PlanId");
        Link<RiskAnalysis, PlannedRoute>("PlanId");
        Link<RouteAlternative, RiskAnalysis>("AnalysisId");
        Link<RouteSegment, RouteAlternative>("AlternativeId");
        Link<OptionRecord, RouteAlternative>("AlternativeId");
        Link<PlannedStop, OptionRecord>("OptionId");
        Link<SegmentAssessment, OptionRecord>("OptionId");
        Link<SegmentAssessment, RouteSegment>("SegmentId");
        Link<ForecastEvidence, SegmentAssessment>("AssessmentId");
        Link<PlanEvent, PlannedRoute>("PlanId");
        Link<PlanEvent, OptionRecord>("OptionId");
        Link<DriverReport, PlannedRoute>("PlanId");
        model.Entity<DriverReport>().Property(x => x.Note).HasMaxLength(300);
        model.Entity<DriverReport>().HasOne<Membership>().WithMany().HasForeignKey(r => new { r.CompanyId, r.UserId })
            .HasPrincipalKey(m => new { m.CompanyId, m.UserId }).OnDelete(DeleteBehavior.Restrict);
        var plan = model.Entity<PlannedRoute>();
        plan.Property(x => x.Version).IsConcurrencyToken();
        plan.HasIndex(x => new { x.CompanyId, x.Status, x.Departure });
        model.Entity<RiskAnalysis>().Property(x => x.Report).HasColumnType("jsonb");
        model.Entity<OptionRecord>().Property(x => x.Metrics).HasColumnType("jsonb");
        model.Entity<ForecastEvidence>().HasOne<ForecastRecord>().WithMany().HasForeignKey(x => x.ForecastId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<ForecastEvidence>().HasOne<ForecastRecord>().WithMany().HasForeignKey(x => x.AlternateId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<AnalysisOperation>().HasIndex(x => new { x.CompanyId, x.PlanId, x.Key }).IsUnique();
        model.Entity<MonthlyUsage>().HasIndex(x => new { x.CompanyId, x.PlanId }).IsUnique();
        model.Entity<MonthlyUsage>().HasIndex(x => new { x.CompanyId, x.Month });
        model.Entity<RiskAnalysis>().HasIndex(x => new { x.CompanyId, x.PlanId, x.Version }).IsUnique();
        model.Entity<RouteSegment>().HasIndex(x => new { x.CompanyId, x.AlternativeId, x.Ordinal }).IsUnique();
        model.Entity<SegmentAssessment>().HasIndex(x => new { x.CompanyId, x.OptionId, x.SegmentId }).IsUnique();
    }
}
