using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Planning;

namespace RouteCast.Api.Billing;

public class Charge : TenantRecord
{
    public string External { get; set; } = "";
    public string Plan { get; set; } = "";
    public int AmountCents { get; set; }
    public bool Paid { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset From { get; set; }
    public DateTimeOffset Until { get; set; }
    public string? Receipt { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var charge = model.Entity<Charge>();
        charge.HasKey(x => new { x.CompanyId, x.Id });
        charge.HasIndex(x => x.External).IsUnique();
        charge.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Company>().HasIndex(x => x.BillingCustomer).IsUnique();
    }
}
