using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Fleet;
using RouteCast.Api.Notifications;
using RouteCast.Api.Planning;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Tests.Registry;
using Xunit;

namespace RouteCast.Domain.Tests.Product;

public partial class CycleTests
{
    private static async Task<(string Path, Guid Option, long Version, int Status, JsonElement Body)> Programmed(Product p, string manager, Draft trip)
    {
        var path = "plans/" + (await p.Ok("plans", manager, trip)).GetProperty("id").GetGuid();
        var analysis = (await p.Ok(path + "/analyze", manager, new Calculation(1, Guid.NewGuid()))).GetProperty("analysisId").GetGuid();
        var option = Planned(await p.Ok($"{path}/analyses/{analysis}/report", manager));
        var (status, body) = await p.Send(path + "/approve", manager, new Decision(2, option.GetProperty("id").GetGuid(), true, true, true));
        Assert.Equal(status == 409, option.GetProperty("clash").ValueKind == JsonValueKind.Object);
        return (path, option.GetProperty("id").GetGuid(), 3, status, body);
    }

    private static (string, string) Keys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(true);
        return (WebEncoders.Base64UrlEncode([4, .. p.Q.X!, .. p.Q.Y!]), WebEncoders.Base64UrlEncode(p.D!));
    }

    [RegistryTests.PostgresFact]
    public async Task VehicleAndDriverCannotOverlap()
    {
        await using var p = await Product.Start("overlap_test", Clock());
        var (manager, _, trip) = await Company(p, 1);
        const string second = "second@example.invalid";
        var other = (await p.Ok("users/invite", manager, new Invite(second, Api.Models.Enums.UserRole.Driver, Phone: "(16) 90000-0001"))).GetProperty("userId").GetGuid();
        await p.Ok("accounts/accept", body: new AcceptInvite(p.Mail.Token(second), "Outra pessoa", Password, true, true));
        Assert.Contains((await p.Ok("users", manager)).EnumerateArray(), u => u.GetProperty("phone").GetString() == "16900000001");

        var first = await Programmed(p, manager, trip);
        Assert.Equal(200, first.Status);
        var sameDriver = await Programmed(p, manager, trip with { Target = trip.Target.AddMinutes(30) });
        Assert.Equal((409, "DriverBusy"), (sameDriver.Status, sameDriver.Body.GetProperty("error").GetString()));
        var sameTruck = await Programmed(p, manager, trip with { Target = trip.Target.AddMinutes(30), DriverId = other });
        Assert.Equal((409, "VehicleBusy"), (sameTruck.Status, sameTruck.Body.GetProperty("error").GetString()));

        var vehicle = new VehicleInput("ABC1234", "Fixture", VehicleBodyType.Open, 350, 60, 5000, 25, false, 2);
        Assert.Equal(400, (await p.Send("vehicles/" + trip.VehicleId, manager, vehicle with { Units = 0 }, HttpMethod.Put)).Status);
        await p.Ok("vehicles/" + trip.VehicleId, manager, vehicle, HttpMethod.Put);
        await p.Ok(sameTruck.Path + "/approve", manager, new Decision(2, sameTruck.Option, true, true, true));
        Assert.Equal((409, "UnitsInUse"), await p.Send("vehicles/" + trip.VehicleId, manager, vehicle with { Units = 1 }, HttpMethod.Put) is var (status, body)
            ? (status, body.GetProperty("error").GetString()) : default);
        var free = await Programmed(p, manager, trip with { Target = trip.Target.AddHours(12) });
        Assert.Equal(200, free.Status);
        var move = await p.Send(free.Path + "/reschedule", manager, new Reschedule(3, Guid.NewGuid(), trip.Target.AddMinutes(20), true, true, true));
        Assert.Equal((409, "DriverBusy"), (move.Status, move.Body.GetProperty("error").GetString()));
        await p.Ok(free.Path + "/reschedule", manager, new Reschedule(3, Guid.NewGuid(), trip.Target.AddHours(14), true, true, true));
    }

    [RegistryTests.PostgresFact]
    public async Task DriverFollowsTheTripFromThePhone()
    {
        var (key, secret) = Keys();
        await using var p = await Product.Start("driver_test", Clock(), ("Push:PublicKey", key), ("Push:PrivateKey", secret));
        var (manager, driver, trip) = await Company(p, 1);
        trip = trip with { Origin = new("Limeira, SP", -22.565, -47.40), Destination = new("Campinas, SP", -22.905, -46.40) };
        p.World.Rain = 80;
        var plan = await Programmed(p, manager, trip);
        Assert.Equal(200, plan.Status);

        Assert.Equal(key, (await p.Ok("push", driver)).GetProperty("key").GetString());
        Assert.Equal(409, (await p.Send("push/test", driver, new { })).Status);
        var device = new DeviceForm("https://fcm.googleapis.com/fcm/send/a", Keys().Item1, WebEncoders.Base64UrlEncode(new byte[16]), "Android");
        Assert.Equal(400, (await p.Send("push", driver, device with { Endpoint = "https://127.0.0.1/a" })).Status);
        Assert.Equal(400, (await p.Send("push", driver, device with { Secret = "abc" })).Status);
        await p.Ok("push", driver, device);
        await p.Ok("push", driver, device);
        await p.Ok("push/test", driver, new { });
        Assert.StartsWith("vapid t=", Assert.Single(p.World.Pushes).Vapid);

        await p.Ok(plan.Path + "/share", manager, new ShareTrip(3, trip.DriverId));
        for (int i = 0; i < 50 && p.World.Pushes.Count < 2; i++) await Task.Delay(100);
        Assert.Equal(2, p.World.Pushes.Count);
        Assert.Equal(JsonValueKind.Null, (await p.Ok(plan.Path, manager)).GetProperty("opened").ValueKind);

        var id = plan.Path[6..];
        var detail = await p.Ok("trips/" + id, driver);
        Assert.NotEqual(JsonValueKind.Null, (await p.Ok(plan.Path, manager)).GetProperty("opened").ValueKind);
        var segment = detail.GetProperty("itinerary")[0];
        Assert.StartsWith("Limeira – ", segment.GetProperty("place").GetString());
        Assert.StartsWith("Chuva de 80 mm/h", segment.GetProperty("condition").GetString());
        Assert.StartsWith("Pare em local seguro", segment.GetProperty("advice").GetString());
        Assert.Single(segment.GetProperty("weather").EnumerateArray());
        var alert = detail.GetProperty("alerts")[0];
        DateTimeOffset At(JsonElement e, string name) => e.GetProperty(name).GetDateTimeOffset();
        Assert.Equal(At(alert, "entry").AddMinutes(-30), At(alert, "due"));
        Assert.Equal(400, (await p.Send("product/notices", manager, new NoticeRules(5), HttpMethod.Put)).Status);
        await p.Ok("product/notices", manager, new NoticeRules(60), HttpMethod.Put);
        alert = (await p.Ok("trips/" + id, driver)).GetProperty("alerts")[0];
        Assert.Equal(At(alert, "entry").AddMinutes(-60), At(alert, "due"));

        await p.Ok("profile", driver, new ProfileForm("Ana Maria", "+55 16 90000-0002"), HttpMethod.Put);
        Assert.Equal(400, (await p.Send("profile", driver, new ProfileForm("Ana Maria", "123"), HttpMethod.Put)).Status);
        Assert.Equal("+5516900000002", (await p.Ok("profile", driver)).GetProperty("phone").GetString());
        Assert.Equal(400, (await p.Send("profile/password", driver, new PasswordForm("errada", "another-password-123"))).Status);
        var renewed = (await p.Ok("profile/password", driver, new PasswordForm(Password, "another-password-123"))).GetProperty("accessToken").GetString();
        Assert.Equal(401, (await p.Send("trips", driver)).Status);
        driver = renewed!;

        p.Clock.Now = At(alert, "due").AddSeconds(30);
        await p.Work();
        var notice = (await p.Ok("inbox", driver)).EnumerateArray().First(x => x.GetProperty("segment").ValueKind == JsonValueKind.Number);
        Assert.Equal("Push", notice.GetProperty("channel").GetString());
        Assert.StartsWith("Limeira", notice.GetProperty("place").GetString());
        Assert.True(At(notice, "retrieved") <= p.Clock.Now);
        Assert.True(At(notice, "accepted") - At(notice, "due") <= TimeSpan.FromMinutes(2));

        var operation = (await p.Ok("trips/" + id, driver)).GetProperty("operation");
        p.Clock.Now = At(operation, "departure").AddMinutes(12);
        operation = (await p.Ok("trips/" + id, driver)).GetProperty("operation");
        await p.Ok($"trips/{id}/start", driver, new StartTrip(operation.GetProperty("version").GetInt64(), true));
        var listed = Assert.Single((await p.Ok("trips", driver)).EnumerateArray());
        Assert.Equal(At((await p.Ok("trips/" + id, driver)).GetProperty("operation"), "arrival"), At(listed, "arrival"));
        Assert.Equal(At(listed, "planned").AddMinutes(12), At(listed, "arrival"));

        var help = new ReportForm(Guid.NewGuid(), ReportKind.Help, p.Clock.Now.AddMinutes(-2), -22.72, -47.10, 12, p.Clock.Now.AddMinutes(-2), " Pneu furado ");
        Assert.Equal(400, (await p.Send($"trips/{id}/reports", driver, help with { Longitude = null })).Status);
        Assert.Equal(404, (await p.Send($"trips/{id}/reports", manager, help)).Status);
        await p.Ok($"trips/{id}/reports", driver, help);
        await p.Ok($"trips/{id}/reports", driver, help);
        await p.Ok($"trips/{id}/reports", driver, new ReportForm(Guid.NewGuid(), ReportKind.Help, p.Clock.Now, -22.72, -47.10, 12, p.Clock.Now.AddDays(-2)));
        Assert.Equal(403, (await p.Send(plan.Path + "/reports", driver)).Status);
        var reports = await p.Ok(plan.Path + "/reports", manager);
        Assert.Equal(2, reports.GetArrayLength());
        Assert.Equal(p.Clock.Now.AddDays(-2), At(reports[0], "locatedAt"));
        Assert.Equal("Pneu furado", reports[1].GetProperty("note").GetString());
        Assert.NotNull(reports[1].GetProperty("place").GetString());
        var informed = (await p.Ok("inbox", manager)).EnumerateArray().Where(x => x.GetProperty("message").GetString() == "DriverHelp").ToArray();
        Assert.Equal(2, informed.Length);
        Assert.Contains(informed, x => x.GetProperty("condition").GetString() == "Pneu furado");

        for (int i = 2; i < 60; i++)
            await p.Ok($"trips/{id}/reports", driver, new ReportForm(Guid.NewGuid(), ReportKind.Stopped, p.Clock.Now));
        Assert.Equal(409, (await p.Send($"trips/{id}/reports", driver, new ReportForm(Guid.NewGuid(), ReportKind.Stopped, p.Clock.Now))).Status);

        p.Clock.Now = p.Clock.Now.AddHours(1);
        var arrived = p.Clock.Now.AddMinutes(-20);
        await p.Ok($"trips/{id}/finish", driver, new FinishTrip(arrived));
        Assert.Equal(arrived, At((await p.Ok("trips/" + id, driver)).GetProperty("operation"), "finished"));
        Assert.Equal(409, (await p.Send($"trips/{id}/reports", driver, new ReportForm(Guid.NewGuid(), ReportKind.Stopped, p.Clock.Now))).Status);

        p.World.PushAnswer = HttpStatusCode.Gone;
        var next = await Programmed(p, manager, trip with { Target = p.Clock.Now.AddHours(48) });
        await p.Ok(next.Path + "/share", manager, new ShareTrip(3, trip.DriverId));
        for (int i = 0; i < 50 && (await p.Ok("push", driver)).GetProperty("devices").GetArrayLength() > 0; i++) await Task.Delay(100);
        Assert.Empty((await p.Ok("push", driver)).GetProperty("devices").EnumerateArray());
        await p.Ok(next.Path + "/cancel?version=3", manager, new { });
        Assert.Contains((await p.Ok("inbox", driver)).EnumerateArray(), x => x.GetProperty("message").GetString() == "TripCancelled");
        Assert.DoesNotContain((await p.Ok("trips", driver)).EnumerateArray(), x => x.GetProperty("id").GetString() == next.Path[6..]);
    }
}
