using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RouteCast.Api.Accounts;
using RouteCast.Domain.Planning;

namespace RouteCast.Api.Billing;

public sealed class StripeGateway(HttpClient http, IConfiguration config, AccountSettings accounts, TimeProvider clock) : IBillingGateway
{
    private const string Version = "2025-06-30.basil", Product = "routecast";
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);
    private readonly string key = config["Stripe:SecretKey"]!;
    public bool Test => key.Contains("_test_", StringComparison.Ordinal);

    public async Task<string> CheckoutAsync(Guid company, string? customer, string email, PlanTerms plan, CancellationToken ct)
    {
        var page = accounts.BaseUri + "#/assinatura";
        var fields = new Dictionary<string, string>
        {
            ["mode"] = "subscription",
            ["locale"] = "pt-BR",
            ["client_reference_id"] = company.ToString(),
            ["success_url"] = page + "/{CHECKOUT_SESSION_ID}",
            ["cancel_url"] = page,
            ["line_items[0][quantity]"] = "1",
            ["line_items[0][price_data][currency]"] = "brl",
            ["line_items[0][price_data][unit_amount]"] = Text(plan.MonthlyCents),
            ["line_items[0][price_data][recurring][interval]"] = "month",
            ["line_items[0][price_data][product]"] = await ProductAsync(ct),
            ["metadata[company]"] = company.ToString(),
            ["metadata[plan]"] = plan.Code,
            ["subscription_data[metadata][company]"] = company.ToString(),
            ["subscription_data[metadata][plan]"] = plan.Code,
            [customer == null ? "customer_email" : "customer"] = customer ?? email
        };
        return (await SendAsync(HttpMethod.Post, "checkout/sessions", ct, fields)).GetProperty("url").GetString()!;
    }

    private async Task<string> ProductAsync(CancellationToken ct)
    {
        try { await SendAsync(HttpMethod.Get, "products/" + Product, ct); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            await SendAsync(HttpMethod.Post, "products", ct, new() { ["id"] = Product, ["name"] = "RouteCast" }, "product-" + Product);
        }
        return Product;
    }

    public async Task<BillingEvent?> SessionAsync(string session, CancellationToken ct)
    {
        if (!session.StartsWith("cs_", StringComparison.Ordinal) || !session.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        return Session(await SendAsync(HttpMethod.Get, $"checkout/sessions/{session}?expand[]=invoice", ct));
    }

    public async Task ChangeAsync(string subscription, PlanTerms plan, CancellationToken ct)
    {
        var item = (await SendAsync(HttpMethod.Get, "subscriptions/" + subscription, ct)).GetProperty("items").GetProperty("data")[0];
        await SendAsync(HttpMethod.Post, "subscriptions/" + subscription, ct, new()
        {
            ["items[0][id]"] = item.GetProperty("id").GetString()!,
            ["items[0][price_data][currency]"] = "brl",
            ["items[0][price_data][product]"] = await ProductAsync(ct),
            ["items[0][price_data][unit_amount]"] = Text(plan.MonthlyCents),
            ["items[0][price_data][recurring][interval]"] = "month",
            ["metadata[plan]"] = plan.Code,
            ["cancel_at_period_end"] = "false"
        });
    }

    public async Task<DateTimeOffset?> CancelAsync(string subscription, bool cancel, CancellationToken ct) => Date(await SendAsync(HttpMethod.Post,
        "subscriptions/" + subscription, ct, new() { ["cancel_at_period_end"] = cancel ? "true" : "false" }), "cancel_at");

    public Task ExcessAsync(string customer, string subscription, Guid usage, int cents, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "invoiceitems", ct, new()
        {
            ["customer"] = customer,
            ["subscription"] = subscription,
            ["amount"] = Text(cents),
            ["currency"] = "brl",
            ["description"] = "Rota excedente",
            ["metadata[usage]"] = usage.ToString()
        }, "excess-" + usage);

    public async Task<string> PortalAsync(string customer, CancellationToken ct) => (await SendAsync(HttpMethod.Post, "billing_portal/sessions", ct,
        new() { ["customer"] = customer, ["return_url"] = accounts.BaseUri + "#/assinatura" })).GetProperty("url").GetString()!;

    public bool TryRead(string body, string? signature, out BillingEvent? change)
    {
        change = null;
        if (!Signed(body, signature)) return false;
        using var document = JsonDocument.Parse(body);
        var item = document.RootElement.GetProperty("data").GetProperty("object").Clone();
        change = document.RootElement.GetProperty("type").GetString() switch
        {
            "checkout.session.completed" => Session(item),
            "invoice.paid" => Invoice(item, BillingChange.Paid),
            "invoice.payment_failed" => Invoice(item, BillingChange.Failed),
            "customer.subscription.updated" => Subscription(item, BillingChange.Scheduled),
            "customer.subscription.deleted" => Subscription(item, BillingChange.Ended),
            _ => null
        };
        return true;
    }

    private bool Signed(string body, string? header)
    {
        if (config["Stripe:WebhookSecret"] is not { Length: > 0 } secret || header == null) return false;
        var parts = header.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToLookup(p => p[0].Trim(), p => p[1]);
        if (!long.TryParse(parts["t"].FirstOrDefault(), out var at) ||
            Math.Abs(clock.GetUtcNow().ToUnixTimeSeconds() - at) > Tolerance.TotalSeconds) return false;
        var expected = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{at}.{body}"))));
        return parts["v1"].Any(v => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(v), expected));
    }

    private static BillingEvent? Session(JsonElement s)
    {
        if (Text(s, "payment_status") != "paid" || Text(s, "subscription") == null) return null;
        return new(BillingChange.Activated, Company(s), Text(s, "customer"))
        {
            Subscription = Text(s, "subscription"),
            Plan = Text(Child(s, "metadata"), "plan"),
            Invoice = Child(s, "invoice") is { ValueKind: JsonValueKind.Object } invoice ? Read(invoice) : null
        };
    }

    private static BillingEvent Invoice(JsonElement i, BillingChange change)
    {
        var details = Child(Child(i, "parent"), "subscription_details");
        if (details.ValueKind != JsonValueKind.Object) details = Child(i, "subscription_details");
        return new(change, Company(details), Text(i, "customer")) { Invoice = Read(i) };
    }

    private static BillingEvent Subscription(JsonElement s, BillingChange change) =>
        new(change, Company(s), Text(s, "customer")) { Subscription = Text(s, "id"), Ends = Date(s, "cancel_at") };

    private static BillingInvoice Read(JsonElement i)
    {
        var at = Date(i, "created")!.Value;
        var periods = Child(Child(i, "lines"), "data") is { ValueKind: JsonValueKind.Array } lines
            ? lines.EnumerateArray().Select(l => Child(l, "period")).Where(p => p.ValueKind == JsonValueKind.Object).ToArray() : [];
        return new(Text(i, "id")!, i.GetProperty("amount_due").GetInt32(), at, periods.Select(p => Date(p, "start")).Max() ?? at,
            periods.Select(p => Date(p, "end")).Max() ?? at, Text(i, "hosted_invoice_url"));
    }

    private static Guid? Company(JsonElement item) => Guid.TryParse(Text(Child(item, "metadata"), "company"), out var id) ? id : null;
    private static JsonElement Child(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) ? value : default;
    private static string? Text(JsonElement e, string name) => Child(e, name) is var v && v.ValueKind == JsonValueKind.String ? v.GetString()
        : v.ValueKind == JsonValueKind.Object ? Text(v, "id") : null;
    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static DateTimeOffset? Date(JsonElement e, string name) =>
        Child(e, name) is { ValueKind: JsonValueKind.Number } v ? DateTimeOffset.FromUnixTimeSeconds(v.GetInt64()) : null;

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, CancellationToken ct,
        Dictionary<string, string>? fields = null, string? idempotency = null)
    {
        using var request = new HttpRequestMessage(method, "https://api.stripe.com/v1/" + path);
        request.Headers.Authorization = new("Bearer", key);
        request.Headers.Add("Stripe-Version", Version);
        if (idempotency != null) request.Headers.Add("Idempotency-Key", idempotency);
        if (fields != null) request.Content = new FormUrlEncodedContent(fields);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }
}
