using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RouteCast.Api.Accounts;
using RouteCast.Api.Connections;
using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Tests.Registry;
using Xunit;

namespace RouteCast.Domain.Tests.Product;

public partial class CycleTests
{
    private sealed record Partner(string Token, Guid General, Guid Refrigerated);

    private static async Task<Partner> Join(Product p, string name, string document, string plan = "Intermediate", AccountKind kind = AccountKind.Company)
    {
        var email = name.ToLowerInvariant() + "@example.invalid";
        await p.Ok("accounts/signup", body: new Signup(name, email, Password, kind, document, true, true));
        await p.Ok("accounts/confirm", body: new LinkRequest(p.Mail.Token(email)));
        var token = (await p.Ok("accounts/login", body: new Credentials(email, Password))).GetProperty("accessToken").GetString()!;
        await p.Query(db => db.Companies.Where(c => c.Name == name).ExecuteUpdateAsync(s => s.SetProperty(c => c.Plan, plan)));
        async Task<Guid> Cargo(CargoCategory category) =>
            (await p.Ok("cargo", token, new { name = category.ToString(), category })).GetProperty("id").GetGuid();
        return new(token, await Cargo(CargoCategory.General), await Cargo(CargoCategory.Refrigerated));
    }

    private static async Task<(string Path, long Version, DateTimeOffset Departure)> Scheduled(Product p, string manager, Draft trip)
    {
        var plan = "plans/" + (await p.Ok("plans", manager, trip)).GetProperty("id").GetGuid();
        var analysis = await p.Ok(plan + "/analyze", manager, new Calculation(1, Guid.NewGuid()));
        var option = Planned(await p.Ok($"{plan}/analyses/{analysis.GetProperty("analysisId").GetGuid()}/report", manager));
        var approved = await p.Ok(plan + "/approve", manager, new Decision(2, option.GetProperty("id").GetGuid(), true, true));
        return (plan, approved.GetProperty("version").GetInt64(), approved.GetProperty("departure").GetDateTimeOffset());
    }

    private static object Demand(Partner partner, DateTimeOffset from, double start = -47.5, double end = -46.5, decimal kg = 600,
        Guid? cargo = null, double latitude = -20) => new
        {
            origin = new Place("Rua Um, 10, Uberaba, MG", latitude, start),
            destination = new Place("Rua Dois, 20, Araxá, MG", latitude, end),
            cargoId = cargo ?? partner.General,
            kg,
            cubicMeters = 3,
            pickupFrom = from,
            pickupUntil = from.AddHours(12)
        };

    private static async Task<JsonElement[]> Opportunities(Product p, string token) =>
        [.. (await p.Ok("connections", token)).GetProperty("opportunities").EnumerateArray()];
    private static OpportunityStatus Status(JsonElement x) => (OpportunityStatus)x.GetProperty("status").GetInt32();
    private static async Task<string[]> Messages(Product p, string token) =>
        [.. (await p.Ok("inbox", token)).EnumerateArray().Select(x => x.GetProperty("message").GetString()!)];

    [RegistryTests.PostgresFact]
    public async Task CompaniesConnectOverSpareCapacity()
    {
        await using var p = await Product.Start("connection_test", Clock());
        var (manager, driver, trip) = await Company(p, 2);
        var partner = await Join(p, "Cooperativa", "11222333000181");
        var stranger = await Join(p, "Terceira", "52998224725", kind: AccountKind.Independent);
        var (plan, version, departure) = await Scheduled(p, manager, trip);
        var planId = Guid.Parse(plan[6..]);

        Assert.Equal(400, (await p.Send("connections/offers", manager, new { kind = 0, planId, kg = 1001, cubicMeters = 5 })).Status);
        Assert.Equal(400, (await p.Send("connections/offers", manager, new { kind = 0, planId, kg = 0, cubicMeters = 5 })).Status);
        Assert.Equal(404, (await p.Send("connections/offers", partner.Token, new { kind = 0, planId, kg = 1000, cubicMeters = 5 })).Status);
        Assert.Equal(403, (await p.Send("connections", driver)).Status);
        await p.Ok("connections/offers", manager, new { kind = 0, planId, kg = 1000, cubicMeters = 5 });
        Assert.Equal(409, (await p.Send("connections/offers", manager, new { kind = 0, planId, kg = 1000, cubicMeters = 5 })).Status);
        Assert.Equal(1, p.World.Calls["router.hereapi.com"]);

        async Task<Guid> Publish(object demand) => (await p.Ok("connections/demands", partner.Token, demand)).GetProperty("id").GetGuid();
        await Publish(Demand(partner, departure, start: -46.5, end: -47.5));
        await Publish(Demand(partner, departure, latitude: -20.3));
        await Publish(Demand(partner, departure.AddDays(1)));
        await Publish(Demand(partner, departure, kg: 1001));
        await Publish(Demand(partner, departure, cargo: partner.Refrigerated));
        Assert.Empty(await Opportunities(p, manager));
        var chosen = await Publish(Demand(partner, departure, latitude: -20.1));
        await Publish(Demand(partner, departure));

        var found = await Opportunities(p, manager);
        Assert.Equal(2, found.Length);
        Assert.True(found[0].GetProperty("score").GetDecimal() > found[1].GetProperty("score").GetDecimal());
        Assert.Equal(44, found[1].GetProperty("detourKm").GetDouble(), 1d);
        Assert.Equal(60, found[1].GetProperty("utilization").GetDecimal());
        Assert.Equal("Cooperativa", found[1].GetProperty("company").GetString());
        Assert.Equal("Uberaba, MG", found[1].GetProperty("from").GetString());
        Assert.InRange(found[1].GetProperty("pickupAt").GetDateTimeOffset(), departure.AddMinutes(30), departure.AddHours(2));
        Assert.Empty(await Opportunities(p, stranger.Token));
        Assert.Contains("NewOpportunities", await Messages(p, manager));
        Assert.Contains("NewOpportunities", await Messages(p, partner.Token));

        var id = found[1].GetProperty("id").GetGuid();
        var path = $"connections/{id}";
        Assert.Equal(404, (await p.Send(path, stranger.Token)).Status);
        Assert.Equal(404, (await p.Send(path + "/interest", stranger.Token, new { })).Status);
        var preview = (await p.Ok(path, partner.Token)).ToString();
        Assert.DoesNotContain("example.invalid", preview);
        Assert.Equal(JsonValueKind.Null, (await p.Ok(path, manager)).GetProperty("contact").ValueKind);
        Assert.DoesNotContain("Rua Um", (await p.Ok(path, manager)).ToString());

        Assert.Equal(409, (await p.Send(path + "/answer", manager, new { accept = true })).Status);
        await p.Ok(path + "/interest", partner.Token, new { });
        Assert.Equal(409, (await p.Send(path + "/answer", partner.Token, new { accept = true })).Status);
        Assert.Equal(409, (await p.Send(path + "/interest", manager, new { })).Status);
        Assert.Contains("InterestReceived", await Messages(p, manager));
        Assert.Equal(204, (await p.Send("product/contact", partner.Token, new { phone = "(34) 99999-0000" }, HttpMethod.Put)).Status);
        var race = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => p.Send(path + "/answer", manager, new { accept = true })));
        Assert.Equal([204, 409], race.Select(r => r.Status).Order());

        var contact = (await p.Ok(path, manager)).GetProperty("contact");
        Assert.Equal(("cooperativa@example.invalid", "34999990000"), (contact.GetProperty("email").GetString(), contact.GetProperty("phone").GetString()));
        Assert.Equal("manager@example.invalid", (await p.Ok(path, partner.Token)).GetProperty("contact").GetProperty("email").GetString());
        Assert.Contains("Rua Um", (await p.Ok(path, manager)).ToString());
        var left = (await p.Ok("connections", manager)).GetProperty("offers")[0];
        Assert.Equal((400m, 2m), (left.GetProperty("kg").GetDecimal(), left.GetProperty("cubicMeters").GetDecimal()));
        Assert.Equal(id, Assert.Single(await Opportunities(p, manager)).GetProperty("id").GetGuid());
        Assert.Equal(409, (await p.Send($"connections/demands/{chosen}", partner.Token, method: HttpMethod.Delete)).Status);
        Assert.Single((await p.Ok("connections/history", manager)).EnumerateArray());
        Assert.Empty((await p.Ok("connections/history", stranger.Token)).EnumerateArray());

        var moved = await p.Ok(plan + "/reschedule", manager, new Reschedule(version, Guid.NewGuid(), trip.Target.AddHours(3), true, true));
        Assert.Contains("ConnectionChanged", await Messages(p, partner.Token));
        Assert.Equal(departure.AddHours(3), (await p.Ok("connections", manager)).GetProperty("offers")[0].GetProperty("departure").GetDateTimeOffset(), TimeSpan.FromSeconds(1));
        await p.Ok($"{plan}/cancel?version={moved.GetProperty("version").GetInt64()}", manager, new { });
        Assert.Contains("ConnectionCancelled", await Messages(p, partner.Token));
        var view = await p.Ok("connections", partner.Token);
        Assert.Equal((int)DemandStatus.Open, view.GetProperty("demands").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == chosen).GetProperty("status").GetInt32());
        Assert.Empty((await p.Ok("connections", manager)).GetProperty("offers").EnumerateArray());
        Assert.Equal(1, p.World.Calls["router.hereapi.com"]);
    }

    [RegistryTests.PostgresFact]
    public async Task ReturnAndSpotOffersFollowForecastAndPlanLimits()
    {
        await using var p = await Product.Start("return_test", Clock());
        var (manager, _, trip) = await Company(p, 2);
        var free = await Join(p, "Pequena", "11222333000181", "Free");
        var (plan, version, _) = await Scheduled(p, manager, trip);
        var planId = Guid.Parse(plan[6..]);
        var vehicle = trip.VehicleId;

        Assert.Equal(400, (await p.Send("connections/offers", manager, new { kind = 1, planId, kg = 5000, cubicMeters = 20 })).Status);
        await p.Ok($"product/vehicles/{vehicle}", manager, new { widthCm = 240, lengthCm = 900, heightCm = 350, tareKg = 5500, grossKg = 14000, high = false }, HttpMethod.Put);
        await p.Ok("connections/offers", manager, new { kind = 1, planId, kg = 5000, cubicMeters = 20 });
        Assert.Equal(2, p.World.Calls["router.hereapi.com"]);
        Assert.Equal(1, (await p.Ok("plans/usage", manager)).GetProperty("used").GetInt32());
        var back = (await p.Ok("connections", manager)).GetProperty("offers")[0];
        Assert.True(back.GetProperty("ready").GetBoolean());
        Assert.Equal("B", back.GetProperty("from").GetString());
        var departure = back.GetProperty("departure").GetDateTimeOffset();

        await p.Ok("connections/demands", free.Token, Demand(free, departure, start: -46.5, end: -47.5));
        await p.Ok("connections/demands", free.Token, Demand(free, departure, start: -46.4, end: -47.4));
        var list = await Opportunities(p, free.Token);
        Assert.Equal(2, list.Length);
        string first = $"connections/{list[0].GetProperty("id").GetGuid()}", second = $"connections/{list[1].GetProperty("id").GetGuid()}";
        await p.Ok(first + "/interest", free.Token, new { });
        var refused = await p.Send(second + "/interest", free.Token, new { });
        Assert.Equal((409, "ConnectionLimit"), (refused.Status, refused.Body.GetProperty("error").GetString()));
        await p.Ok(first + "/answer", manager, new { accept = false });
        Assert.Contains("ConnectionDeclined", await Messages(p, free.Token));
        await p.Ok(second + "/interest", free.Token, new { });
        await p.Ok(second + "/answer", manager, new { accept = true });
        Assert.Equal(1, (await p.Ok("connections", free.Token)).GetProperty("used").GetInt32());

        await p.Ok(plan + "/reschedule", manager, new Reschedule(version, Guid.NewGuid(), trip.Target.AddHours(2), true, true));
        for (int i = 0; i < 100 && !(await Messages(p, free.Token)).Contains("ConnectionChanged"); i++) await Task.Delay(100);
        back = (await p.Ok("connections", manager)).GetProperty("offers")[0];
        Assert.Equal(departure.AddHours(2), back.GetProperty("departure").GetDateTimeOffset(), TimeSpan.FromSeconds(1));
        Assert.Equal(2, p.World.Calls["router.hereapi.com"]);

        object Spot(DateTimeOffset at) => new
        {
            kind = 2, kg = 3000, cubicMeters = 10, vehicleId = vehicle, departure = at,
            origin = new Place("A", -20, -48), destination = new Place("B", -20, -46)
        };
        p.World.Rain = 80;
        p.Clock.Now = p.Clock.Now.AddHours(1);
        var storm = p.Clock.Now.AddHours(30);
        await p.Ok("connections/offers", manager, Spot(storm));
        await p.Ok("connections/demands", free.Token, Demand(free, storm));
        Assert.DoesNotContain(await Opportunities(p, manager), o => o.GetProperty("kind").GetInt32() == (int)OfferKind.Spot);
        p.World.Rain = 0;
        p.Clock.Now = p.Clock.Now.AddHours(7);
        await p.App.Services.GetRequiredService<ConnectionReview>().Run(default);
        var calm = Assert.Single(await Opportunities(p, manager), o => o.GetProperty("kind").GetInt32() == (int)OfferKind.Spot);
        Assert.Equal(0, calm.GetProperty("level").GetInt32());

        await p.Ok("connections/offers", manager, Spot(p.Clock.Now.AddDays(20)));
        Assert.Single((await p.Ok("connections", manager)).GetProperty("offers").EnumerateArray(), o => !o.GetProperty("ready").GetBoolean());

        p.Clock.Now = storm.AddHours(5);
        var late = await p.Send($"connections/{calm.GetProperty("id").GetGuid()}/interest", manager, new { });
        Assert.Equal((409, "OpportunityExpired"), (late.Status, late.Body.GetProperty("error").GetString()));
        Assert.Equal((int)OpportunityStatus.Expired, (await p.Ok($"connections/{calm.GetProperty("id").GetGuid()}", manager))
            .GetProperty("opportunity").GetProperty("status").GetInt32());
    }
}
