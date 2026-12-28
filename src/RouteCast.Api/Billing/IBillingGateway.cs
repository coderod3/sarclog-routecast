using RouteCast.Domain.Planning;

namespace RouteCast.Api.Billing;

public enum BillingChange { Activated, Paid, Failed, Scheduled, Ended }

public sealed record BillingInvoice(string Id, int AmountCents, DateTimeOffset At, DateTimeOffset From, DateTimeOffset Until, string? Receipt);

public sealed record BillingEvent(BillingChange Change, Guid? Company, string? Customer)
{
    public string? Subscription { get; init; }
    public string? Plan { get; init; }
    public DateTimeOffset? Ends { get; init; }
    public BillingInvoice? Invoice { get; init; }
}

public interface IBillingGateway
{
    bool Test { get; }
    Task<string> CheckoutAsync(Guid company, string? customer, string email, PlanTerms plan, CancellationToken ct);
    Task<BillingEvent?> SessionAsync(string session, CancellationToken ct);
    Task ChangeAsync(string subscription, PlanTerms plan, CancellationToken ct);
    Task<DateTimeOffset?> CancelAsync(string subscription, bool cancel, CancellationToken ct);
    Task ExcessAsync(string customer, string subscription, Guid usage, int cents, CancellationToken ct);
    Task<string> PortalAsync(string customer, CancellationToken ct);
    bool TryRead(string body, string? signature, out BillingEvent? change);
}
