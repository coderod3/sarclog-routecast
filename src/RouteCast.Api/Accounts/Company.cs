using RouteCast.Api.Models;
using RouteCast.Domain.Registry;

namespace RouteCast.Api.Accounts;

public sealed class Company
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string Document { get; set; }
    public AccountKind Kind { get; set; }
    public string? Phone { get; set; }
    public string Plan { get; set; } = "Free";
    public int DailyHours { get; set; } = 10;
    public bool Meal { get; set; }
    public int LeadMinutes { get; set; } = 30;
    public string? BillingCustomer { get; set; }
    public string? BillingSubscription { get; set; }
    public DateTimeOffset? PlanEnds { get; set; }
    public bool PaymentFailed { get; set; }
    public bool Active { get; set; } = true;
}

public sealed class Membership
{
    public Guid UserId { get; set; }
    public required User User { get; set; }
    public Guid CompanyId { get; set; }
    public required Company Company { get; set; }
    public bool Active { get; set; } = true;
    public bool Confirmed { get; set; }
    public string? Phone { get; set; }
    public Guid Stamp { get; set; } = Guid.NewGuid();
    public required string TermsVersion { get; set; }
    public required string PrivacyVersion { get; set; }
    public DateTimeOffset AcceptedUtc { get; set; }
    public string? ConfirmationHash { get; set; }
    public DateTimeOffset? ConfirmationExpiry { get; set; }
    public string? InvitationHash { get; set; }
    public DateTimeOffset? InvitationExpiry { get; set; }
    public string? ResetHash { get; set; }
    public DateTimeOffset? ResetExpiry { get; set; }
}
