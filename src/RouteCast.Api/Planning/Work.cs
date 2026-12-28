using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;

namespace RouteCast.Api.Planning;

public enum WorkKind { Monitor, Forecast, Late, Delivery }
public enum WorkState { Pending, Running, Done, Cancelled, Failed, Uncertain }

public class Work : TenantRecord
{
    public Guid? PlanId { get; set; }
    public Guid? OpportunityId { get; set; }
    public Guid? Approval { get; set; }
    public long Revision { get; set; }
    public WorkKind Kind { get; set; }
    public string Key { get; set; } = "";
    public DateTimeOffset Due { get; set; }
    public DateTimeOffset Ready { get; set; }
    public WorkState State { get; set; }
    public Guid? Lease { get; set; }
    public int Attempt { get; set; }
    public string? Error { get; set; }
    public Guid? Recipient { get; set; }
    public string? Message { get; set; }
    public string? Channel { get; set; }
    public DateTimeOffset? Attempted { get; set; }
    public DateTimeOffset? Accepted { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public DateTimeOffset? RelevantUntil { get; set; }
    public string? Forecast { get; set; }
    public int? Segment { get; set; }
    public RouteCast.Domain.Risk.RiskLevel? Level { get; set; }
    public DateTimeOffset? Entry { get; set; }
    public string? Place { get; set; }
    public string? Condition { get; set; }
}

public class RouteInvite : TenantRecord
{
    public Guid PlanId { get; set; }
    public Guid Approval { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset Expires { get; set; }
    public DateTimeOffset? Accepted { get; set; }
    public string? Hash { get; set; }
}

internal static class OperationsModel
{
    public static void Configure(ModelBuilder model)
    {
        var work = model.Entity<Work>();
        work.HasKey(x => new { x.CompanyId, x.Id });
        work.HasIndex(x => new { x.CompanyId, x.PlanId, x.Key }).IsUnique();
        work.HasIndex(x => new { x.State, x.Ready });
        work.HasOne<PlannedRoute>().WithMany().HasForeignKey(x => new { x.CompanyId, x.PlanId }).OnDelete(DeleteBehavior.Restrict);
        work.HasOne<OptionRecord>().WithMany().HasForeignKey(x => new { x.CompanyId, x.Approval }).OnDelete(DeleteBehavior.Restrict);
        work.HasOne<Membership>().WithMany().HasForeignKey(x => new { x.CompanyId, x.Recipient })
            .HasPrincipalKey(m => new { m.CompanyId, m.UserId }).OnDelete(DeleteBehavior.Restrict);
        var invite = model.Entity<RouteInvite>();
        invite.HasKey(x => new { x.CompanyId, x.Id });
        invite.HasIndex(x => x.Hash).IsUnique();
        invite.HasOne<PlannedRoute>().WithMany().HasForeignKey(x => new { x.CompanyId, x.PlanId }).OnDelete(DeleteBehavior.Restrict);
        invite.HasOne<OptionRecord>().WithMany().HasForeignKey(x => new { x.CompanyId, x.Approval }).OnDelete(DeleteBehavior.Restrict);
        invite.HasOne<Membership>().WithMany().HasForeignKey(x => new { x.CompanyId, x.UserId })
            .HasPrincipalKey(m => new { m.CompanyId, m.UserId }).OnDelete(DeleteBehavior.Restrict);
    }
}
