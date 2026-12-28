using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RouteCast.Api.Billing;
using RouteCast.Api.Planning;
using RouteCast.Domain.Tests.Registry;
using Xunit;

namespace RouteCast.Domain.Tests.Product;

public partial class CycleTests
{
    private const string WebhookSecret = "whsec_fixture";

    private static async Task<int> Webhook(Product p, string type, object item, string? secret = null)
    {
        var body = JsonSerializer.Serialize(new { type, data = new Dictionary<string, object> { ["object"] = item } });
        long at = p.Clock.Now.ToUnixTimeSeconds();
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? WebhookSecret), Encoding.UTF8.GetBytes($"{at}.{body}")));
        using var request = new HttpRequestMessage(HttpMethod.Post, "billing/webhook") { Content = new StringContent(body, new MediaTypeHeaderValue("application/json")) };
        request.Headers.Add("Stripe-Signature", $"t={at},v1={signature}");
        using var response = await p.Http.SendAsync(request);
        return (int)response.StatusCode;
    }

    [RegistryTests.PostgresFact]
    public async Task SubscriptionIsHiredChangedChargedAndEnded()
    {
        await using var p = await Product.Start("subscription_test", Clock(), ("Stripe:SecretKey", "sk_test_fixture"), ("Stripe:WebhookSecret", WebhookSecret));
        var (manager, driver, trip) = await Company(p, 1);
        var company = await p.Query(db => db.Companies.Select(c => c.Id).SingleAsync());
        await p.Query(db => db.Companies.ExecuteUpdateAsync(s => s.SetProperty(c => c.Plan, "Free")));
        Assert.Equal(403, (await p.Send("subscription", driver)).Status);
        Assert.Equal(502, (await p.Send("subscription", manager, new PlanChoice("Intermediate"))).Status);
        Assert.Equal(400, (await p.Send("subscription", manager, new PlanChoice("Outro"))).Status);

        long now = p.Clock.Now.ToUnixTimeSeconds();
        object Invoice(string id, int cents) => new
        {
            id,
            customer = "cus_1",
            amount_due = cents,
            created = now,
            hosted_invoice_url = "https://invoice.stripe.com/x",
            lines = new { data = new[] { new { period = new { start = now, end = now + 2592000 } } } },
            parent = new { subscription_details = new { metadata = new { company } } }
        };
        object Session(string status) => new
        {
            payment_status = status,
            customer = "cus_1",
            subscription = "sub_1",
            metadata = new { company, plan = "Intermediate" },
            invoice = Invoice("in_1", 14990)
        };
        var paid = "unpaid";
        p.World.Billing = path => path switch
        {
            "products/routecast" when p.World.Payments.All(x => x.Path != "products") => null,
            "checkout/sessions" => new { url = "https://checkout.stripe.com/x" },
            "checkout/sessions/cs_test_1" => Session(paid),
            "subscriptions/sub_1" => new { items = new { data = new[] { new { id = "si_1", price = new { product = "prod_1" } } } }, cancel_at = now + 2592000 },
            _ => new { id = "ok" }
        };
        var checkout = await p.Ok("subscription", manager, new PlanChoice("Intermediate"));
        Assert.Equal("https://checkout.stripe.com/x", checkout.GetProperty("url").GetString());
        var sent = Assert.Single(p.World.Payments, x => x.Path == "checkout/sessions");
        Assert.Equal("routecast", sent.Fields["line_items[0][price_data][product]"]);
        Assert.Equal(("14990", "brl", "month"), (sent.Fields["line_items[0][price_data][unit_amount]"],
            sent.Fields["line_items[0][price_data][currency]"], sent.Fields["line_items[0][price_data][recurring][interval]"]));
        Assert.EndsWith("#/assinatura/{CHECKOUT_SESSION_ID}", sent.Fields["success_url"]);

        Assert.Equal(404, (await p.Send("subscription/confirm", manager, new CheckoutReturn("cs_test_1"))).Status);
        Assert.Equal(404, (await p.Send("subscription/confirm", manager, new CheckoutReturn("cs_../x"))).Status);
        paid = "paid";
        await p.Ok("subscription/confirm", manager, new CheckoutReturn("cs_test_1"));
        Assert.Equal(200, await Webhook(p, "checkout.session.completed", Session("paid")));
        Assert.Equal(200, await Webhook(p, "invoice.paid", Invoice("in_1", 14990)));
        var state = await p.Ok("subscription", manager);
        Assert.Equal("Intermediate", state.GetProperty("plan").GetString());
        Assert.True(state.GetProperty("test").GetBoolean());
        Assert.Equal(14990, Assert.Single(state.GetProperty("charges").EnumerateArray()).GetProperty("amountCents").GetInt32());

        await p.Ok("subscription", manager, new PlanChoice("Scalable"));
        Assert.Contains(p.World.Payments, x => x.Fields.GetValueOrDefault("items[0][price_data][unit_amount]") == "17990" &&
            x.Fields["items[0][price_data][product]"] == "routecast");
        Assert.Single(p.World.Payments, x => x.Path == "products");
        Assert.Equal(409, (await p.Send("subscription", manager, new PlanChoice("Scalable"))).Status);

        var plans = new List<Guid>();
        for (int i = 0; i < 2; i++)
            plans.Add((await p.Ok("plans", manager, trip with { Target = trip.Target.AddHours(i) })).GetProperty("id").GetGuid());
        await p.Query(async db =>
        {
            for (int i = 0; i < 49; i++)
            {
                var filler = new PlannedRoute { CompanyId = company, VehicleId = trip.VehicleId, CargoId = trip.CargoId, DriverId = trip.DriverId,
                    Draft = JsonSerializer.Serialize(trip), Status = RouteCast.Domain.Planning.PlanStatus.Cancelled };
                db.Add(filler);
                db.Add(new MonthlyUsage { CompanyId = company, PlanId = filler.Id, Month = int.Parse(p.Clock.Now.ToOffset(TimeSpan.FromHours(-3)).ToString("yyyyMM")) });
            }
            return await db.SaveChangesAsync();
        });
        foreach (var plan in plans) await p.Ok($"plans/{plan}/analyze", manager, new Calculation(1, Guid.NewGuid()));
        for (int i = 0; i < 50 && p.World.Payments.All(x => x.Path != "invoiceitems"); i++) await Task.Delay(100);
        var excess = Assert.Single(p.World.Payments, x => x.Path == "invoiceitems");
        Assert.Equal(("220", "cus_1", "sub_1"), (excess.Fields["amount"], excess.Fields["customer"], excess.Fields["subscription"]));
        await using (var scope = p.App.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<SubscriptionService>().Settle(company, default);
        Assert.Single(p.World.Payments, x => x.Path == "invoiceitems");
        var codes = (await p.Ok("inbox", manager)).EnumerateArray().Select(x => x.GetProperty("message").GetString()).ToArray();
        Assert.Equal(["UsageExcess", "UsageReached"], codes.Order());

        Assert.Equal(400, await Webhook(p, "invoice.payment_failed", Invoice("in_2", 18210), "outro"));
        Assert.Equal(200, await Webhook(p, "invoice.payment_failed", Invoice("in_2", 18210)));
        Assert.True((await p.Ok("subscription", manager)).GetProperty("paymentFailed").GetBoolean());
        Assert.Equal(200, await Webhook(p, "invoice.paid", Invoice("in_2", 18210)));
        state = await p.Ok("subscription", manager);
        Assert.False(state.GetProperty("paymentFailed").GetBoolean());
        Assert.All(state.GetProperty("charges").EnumerateArray(), c => Assert.True(c.GetProperty("paid").GetBoolean()));

        await p.Ok("subscription", manager, new PlanChoice("Free"));
        state = await p.Ok("subscription", manager);
        Assert.Equal(("Scalable", now + 2592000), (state.GetProperty("plan").GetString(), state.GetProperty("planEnds").GetDateTimeOffset().ToUnixTimeSeconds()));
        Assert.Equal(200, await Webhook(p, "customer.subscription.deleted", new { id = "sub_1", customer = "cus_1", metadata = new { company } }));
        Assert.Equal("Free", (await p.Ok("subscription", manager)).GetProperty("plan").GetString());
        await p.Ok("subscription/confirm", manager, new CheckoutReturn("cs_test_1"));
        Assert.Equal("Free", (await p.Ok("subscription", manager)).GetProperty("plan").GetString());
        Assert.Equal(409, await Webhook(p, "invoice.paid", new { id = "in_9", customer = "cus_9", amount_due = 1, created = now }));
    }
}
