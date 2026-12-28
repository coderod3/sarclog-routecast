using RouteCast.Api.Billing;
using RouteCast.Domain.Planning;

namespace RouteCast.Demo;

public sealed class SimulatedBilling(TimeProvider clock) : IBillingGateway
{
    public bool Test => true;

    public Task<string> CheckoutAsync(Guid company, string? customer, string email, PlanTerms plan, CancellationToken ct) =>
        Task.FromResult($"#/assinatura/teste_{company:N}_{plan.Code}_{Guid.NewGuid():N}");

    public Task<BillingEvent?> SessionAsync(string session, CancellationToken ct)
    {
        var parts = session.Split('_');
        if (parts.Length != 4 || !Guid.TryParse(parts[1], out var company) || Plans.Find(parts[2]) is not { } plan) return Task.FromResult<BillingEvent?>(null);
        var now = clock.GetUtcNow();
        return Task.FromResult<BillingEvent?>(new(BillingChange.Activated, company, "cliente_" + company.ToString("N"))
        {
            Subscription = "assinatura_" + parts[3],
            Plan = plan.Code,
            Invoice = new("cobranca_" + parts[3], plan.MonthlyCents, now, now, now.AddMonths(1), null)
        });
    }

    public Task ChangeAsync(string subscription, PlanTerms plan, CancellationToken ct) => Task.CompletedTask;
    public Task<DateTimeOffset?> CancelAsync(string subscription, bool cancel, CancellationToken ct) =>
        Task.FromResult<DateTimeOffset?>(cancel ? clock.GetUtcNow().AddMonths(1) : null);
    public Task ExcessAsync(string customer, string subscription, Guid usage, int cents, CancellationToken ct) => Task.CompletedTask;
    public Task<string> PortalAsync(string customer, CancellationToken ct) => Task.FromResult("#/assinatura");
    public bool TryRead(string body, string? signature, out BillingEvent? change)
    {
        change = null;
        return false;
    }
}
