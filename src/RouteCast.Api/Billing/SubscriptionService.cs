using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Planning;
using RouteCast.Domain.Planning;

namespace RouteCast.Api.Billing;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record PlanChoice(string Plan);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CheckoutReturn(string Session);

public static class BillingEndpoints
{
    public static void AddBilling(this IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<SubscriptionService>();
        if (string.IsNullOrWhiteSpace(config["Stripe:SecretKey"])) return;
        services.AddHttpClient<IBillingGateway, StripeGateway>(client => client.Timeout = TimeSpan.FromSeconds(20));
    }

    public static void MapBilling(this RouteGroupBuilder root, RouteGroupBuilder managers)
    {
        var group = managers.MapGroup("/subscription");
        group.MapGet("/", (SubscriptionService s, CancellationToken ct) => s.Show(ct));
        group.MapPost("/", (PlanChoice input, SubscriptionService s, CancellationToken ct) => s.Change(input, ct));
        group.MapPost("/confirm", (CheckoutReturn input, SubscriptionService s, CancellationToken ct) => s.Confirm(input, ct));
        group.MapPost("/portal", (SubscriptionService s, CancellationToken ct) => s.Portal(ct));
        root.MapPost("/billing/webhook", async (HttpRequest request, SubscriptionService s, CancellationToken ct) =>
        {
            using var reader = new StreamReader(request.Body);
            return await s.Receive(await reader.ReadToEndAsync(ct), request.Headers["Stripe-Signature"], ct);
        }).ExcludeFromDescription();
    }
}

public sealed class SubscriptionService(RouteCastDbContext db, Tenant tenant, TimeProvider clock, TimeZoneInfo zone, JobQueue queue,
    ILogger<SubscriptionService> log, IBillingGateway? gateway = null)
{
    private static IResult Unavailable => Results.Json(new { error = "BillingUnavailable" }, statusCode: 503);

    public async Task<IResult> Show(CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == tenant.Id, ct);
        int month = PlanningPolicy.Month(clock.GetUtcNow(), zone);
        var usage = db.Set<MonthlyUsage>().Where(u => u.CompanyId == tenant.Id && u.Month == month);
        return Results.Ok(new
        {
            company.Plan,
            company.PlanEnds,
            company.PaymentFailed,
            subscribed = company.BillingSubscription != null,
            available = gateway != null,
            test = gateway?.Test == true,
            used = await usage.CountAsync(ct),
            excess = await usage.CountAsync(u => u.Excess, ct),
            plans = Plans.All,
            charges = await db.Set<Charge>().Where(c => c.CompanyId == tenant.Id).OrderByDescending(c => c.At).Take(24)
                .Select(c => new { c.Id, c.Plan, c.AmountCents, c.Paid, c.At, c.From, c.Until, c.Receipt }).ToListAsync(ct)
        });
    }

    public Task<IResult> Change(PlanChoice input, CancellationToken ct) => Guarded(async () =>
    {
        if (Plans.Find(input.Plan) is not { } plan) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        if (company.BillingSubscription is not { } subscription)
        {
            if (plan.Code == company.Plan) return Results.Conflict();
            if (plan.MonthlyCents > 0)
            {
                if (gateway == null) return Unavailable;
                var email = await db.Users.Where(u => u.Id == tenant.UserId).Select(u => u.Email).SingleAsync(ct);
                return Results.Ok(new { url = await gateway.CheckoutAsync(company.Id, company.BillingCustomer, email, plan, ct) });
            }
            company.Plan = plan.Code;
        }
        else
        {
            if (gateway == null) return Unavailable;
            if (plan.MonthlyCents == 0) company.PlanEnds = await gateway.CancelAsync(subscription, true, ct);
            else if (plan.Code != company.Plan)
            {
                await gateway.ChangeAsync(subscription, plan, ct);
                company.Plan = plan.Code;
                company.PlanEnds = null;
            }
            else if (company.PlanEnds == null) return Results.Conflict();
            else company.PlanEnds = await gateway.CancelAsync(subscription, false, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { url = (string?)null });
    });

    public Task<IResult> Confirm(CheckoutReturn input, CancellationToken ct) => Guarded(async () =>
    {
        if (gateway == null) return Unavailable;
        if (input.Session?.Length is not (> 0 and <= 200)) return Results.BadRequest();
        var change = await gateway.SessionAsync(input.Session, ct);
        if (change?.Company != tenant.Id) return Results.NotFound();
        await Apply(change, ct);
        return Results.NoContent();
    });

    public Task<IResult> Portal(CancellationToken ct) => Guarded(async () =>
    {
        var customer = await db.Companies.Where(c => c.Id == tenant.Id).Select(c => c.BillingCustomer).SingleAsync(ct);
        return gateway == null || customer == null ? Unavailable : Results.Ok(new { url = await gateway.PortalAsync(customer, ct) });
    });

    public async Task<IResult> Receive(string body, string? signature, CancellationToken ct)
    {
        if (gateway == null) return Unavailable;
        if (!gateway.TryRead(body, signature, out var change)) return Results.BadRequest();
        return change == null || await Apply(change, ct) ? Results.Ok() : Results.Conflict();
    }

    private async Task<IResult> Guarded(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (HttpRequestException e)
        {
            log.LogWarning("Billing request failed ({Status}).", (int?)e.StatusCode);
            return Results.Json(new { error = "BillingFailed" }, statusCode: 502);
        }
    }

    private async Task<bool> Apply(BillingEvent change, CancellationToken ct)
    {
        var id = change.Company ?? await db.Companies.Where(c => c.BillingCustomer == change.Customer && change.Customer != null)
            .Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct);
        if (id == null) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.Companies.FromSqlInterpolated($"""SELECT * FROM "Companies" WHERE "Id" = {id} FOR UPDATE""").SingleOrDefaultAsync(ct);
        if (company == null) return false;
        string? notice = null;
        bool current = change.Subscription != null && change.Subscription == company.BillingSubscription;
        switch (change.Change)
        {
            case BillingChange.Activated when !current && change.Invoice != null && await Known(change.Invoice.Id, ct):
                return true;
            case BillingChange.Activated when !current && Plans.Find(change.Plan) is { } plan:
                company.Plan = plan.Code;
                company.BillingCustomer = change.Customer;
                company.BillingSubscription = change.Subscription;
                company.PlanEnds = null;
                company.PaymentFailed = false;
                var now = clock.GetUtcNow();
                await db.Set<MonthlyUsage>().Where(u => u.CompanyId == id && u.Excess && u.Billed == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.Billed, now), ct);
                break;
            case BillingChange.Paid:
                company.PaymentFailed = false;
                break;
            case BillingChange.Failed:
                if (!company.PaymentFailed) notice = "PaymentFailed";
                company.PaymentFailed = true;
                break;
            case BillingChange.Scheduled when current:
                company.PlanEnds = change.Ends;
                break;
            case BillingChange.Ended when current:
                company.Plan = Plans.Free.Code;
                company.BillingSubscription = null;
                company.PlanEnds = null;
                company.PaymentFailed = false;
                notice = "PlanEnded";
                break;
        }
        if (change.Invoice is { AmountCents: > 0 } invoice) await Record(company, invoice, change.Change != BillingChange.Failed, ct);
        var deliveries = notice == null ? [] : await Notify(company.Id, notice, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        foreach (var delivery in deliveries) queue.Post(new(company.Id, Delivery: delivery));
        return true;
    }

    private Task<bool> Known(string invoice, CancellationToken ct) => db.Set<Charge>().AnyAsync(c => c.External == invoice, ct);

    private async Task Record(Company company, BillingInvoice invoice, bool paid, CancellationToken ct)
    {
        var charge = await db.Set<Charge>().SingleOrDefaultAsync(c => c.External == invoice.Id, ct);
        if (charge == null) db.Add(charge = new Charge { CompanyId = company.Id, External = invoice.Id, Plan = company.Plan });
        charge.AmountCents = invoice.AmountCents;
        charge.Paid |= paid;
        (charge.At, charge.From, charge.Until, charge.Receipt) = (invoice.At, invoice.From, invoice.Until, invoice.Receipt);
    }

    private async Task<Guid[]> Notify(Guid company, string message, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var items = (await db.Memberships.Where(m => m.CompanyId == company && m.Active && m.Confirmed && m.User.Role == UserRole.Manager)
            .Select(m => m.UserId).ToListAsync(ct)).Select(user => new Work
            {
                CompanyId = company,
                Kind = WorkKind.Delivery,
                Key = $"billing/{message}/{user}/{now.UtcTicks}",
                Due = now,
                Ready = now,
                Recipient = user,
                Message = message
            }).ToArray();
        db.AddRange(items);
        return [.. items.Select(i => i.Id)];
    }

    public async Task Settle(Guid id, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == id, ct);
        if (gateway == null || company is not { BillingCustomer: { } customer, BillingSubscription: { } subscription } ||
            Plans.Find(company.Plan)?.ExcessCents is not { } cents) return;
        foreach (var usage in await db.Set<MonthlyUsage>().Where(u => u.CompanyId == id && u.Excess && u.Billed == null).ToListAsync(ct))
        {
            await gateway.ExcessAsync(customer, subscription, usage.Id, cents, ct);
            usage.Billed = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
    }
}
