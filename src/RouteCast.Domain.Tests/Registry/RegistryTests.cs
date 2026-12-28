using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using RouteCast.Api.Accounts;
using RouteCast.Api.Providers;
using RouteCast.Api.Data;
using RouteCast.Api.Data.Config;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Registry;

public partial class RegistryTests(ITestOutputHelper log)
{
    [Theory]
    [InlineData("529.982.247-25", true)]
    [InlineData("52998224724", false)]
    [InlineData("11111111111", false)]
    [InlineData("11.222.333/0001-81", true)]
    [InlineData("12.ABC.345/01DE-35", true)]
    [InlineData("12.ABC.345/01DE-36", false)]
    [InlineData("12.ABC.345/01DE-3Z", false)]
    public void VerifyDigits(string document, bool valid) => Assert.Equal(valid, Registration.Document(document) != null);

    [Fact]
    public void ProfilesAndPlates()
    {
        Assert.Equal("ABC1234", Registration.Plate("abc-1234"));
        Assert.Equal("DEF1G23", Registration.Plate("def1g23"));
        Assert.Null(Registration.Plate("A-BC1234"));
        var profiles = Enum.GetValues<CargoCategory>().Select(Registration.Defaults).ToArray();
        Assert.All(profiles, p => Assert.True(p.IsValid()));
        Assert.Equal(35, profiles[0].UpperTemperatureLimitCelsius);
        Assert.Equal(30, profiles[1].UpperTemperatureLimitCelsius);
        Assert.Equal(5, profiles[1].LowerTemperatureLimitCelsius);
        Assert.Equal(SensitivityLevel.High, profiles[2].RainSensitivity);
        Assert.Equal(SensitivityLevel.High, profiles[3].VibrationSensitivity);
        Assert.Equal(SensitivityLevel.Low, profiles[4].TemperatureSensitivity);
        Assert.False((profiles[0] with { LowerTemperatureLimitCelsius = 36 }).IsValid());
        Assert.False((profiles[0] with { UpperTemperatureLimitCelsius = null }).IsValid());
    }

    internal sealed class Mailbox : IEmailSender
    {
        public readonly ConcurrentDictionary<string, Uri> Links = new();
        public Task SendAsync(string email, Uri link, MailContext context, CancellationToken ct)
        {
            Assert.Equal("localhost", link.Host);
            Links[email] = link;
            return Task.CompletedTask;
        }
        public readonly ConcurrentQueue<(string Service, int Percent)> Quotas = new();
        public Task QuotaAsync(string service, int percent, DateTimeOffset reset)
        {
            Quotas.Enqueue((service, percent));
            return Task.CompletedTask;
        }
        public string Token(string email) => Links[email].Fragment.Split('=')[1];
    }

    internal sealed class PostgresFact : FactAttribute
    {
        public PostgresFact()
        {
            if (Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET") == null)
                Skip = "Run scripts/dev/check.sh backend, which creates an isolated PostgreSQL instance.";
        }
    }

    internal static WebApplicationBuilder TestHost(string connection, params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration["ConnectionStrings:DefaultConnection"] = connection;
        foreach (var (key, value) in settings) builder.Configuration[key] = value;
        builder.Services.AddMemoryCache();
        builder.Services.AddDbContext<RouteCastDbContext>(o => o.UseRouteCast(connection));
        builder.Services.AddRouteCastPasswords();
        builder.Services.AddRegistry(builder.Configuration);
        builder.Services.AddProviders(builder.Configuration);
        return builder;
    }

    [PostgresFact]
    public async Task PostgresHttpLifecycle()
    {
        var socket = Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET")!;
        Assert.Matches(@"^/tmp/routecast-test-[A-Za-z0-9]{8}$", socket);
        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = socket,
            Database = "routecast_test",
            Username = Environment.UserName,
            Pooling = false
        };
        var builder = TestHost(cs.ConnectionString);
        var mail = new Mailbox();
        builder.Services.AddSingleton<IEmailSender>(mail);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseRegistryGuard();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRegistry();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        Assert.Equal("routecast_test", db.Database.GetDbConnection().Database);
        Assert.Equal(socket, new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()).Host);
        await db.GetService<IMigrator>().MigrateAsync("20260823200041_InitialCreate");
        var legacy = new User
        {
            Id = Guid.NewGuid(),
            Name = "Legacy",
            Email = "old@example.invalid",
            Role = UserRole.Administrator
        };
        string password = Guid.NewGuid().ToString();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var watch = Stopwatch.StartNew();
        legacy.PasswordHash = hasher.HashPassword(legacy, password);
        log.WriteLine($"IdentityV3 hash ms={watch.ElapsedMilliseconds}");
        db.Users.Add(legacy);
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Memberships.ToListAsync());
        Assert.Equal(0, (int)(await db.Users.AsNoTracking().SingleAsync()).Role);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/registry/") };
        async Task<HttpResponseMessage> Call(string path, object? body = null, string? bearer = null, HttpMethod? method = null)
        {
            using var req = new HttpRequestMessage(method ?? (body == null ? HttpMethod.Get : HttpMethod.Post), path);
            if (body != null) req.Content = JsonContent.Create(body);
            if (bearer != null) req.Headers.Authorization = new("Bearer", bearer);
            return await http.SendAsync(req);
        }
        async Task<JsonElement> Ok(Task<HttpResponseMessage> call)
        {
            using var response = await call;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task<string> Login(string email, string pass) =>
            (await Ok(Call("accounts/login", new Credentials(email, pass)))).GetProperty("accessToken").GetString()!;
        async Task Expect(int status, Task<HttpResponseMessage> task)
        {
            using var res = await task;
            Assert.Equal(status, (int)res.StatusCode);
        }
        const string a = "one@example.invalid", b = "two@example.invalid";
        var signup = new Signup("Fixture", a, password, AccountKind.Company, "12ABC34501DE35", true, true);
        await Expect(400, Call("accounts/signup", signup with { AcceptPrivacy = false }));
        await Expect(400, Call("accounts/signup", signup with { Document = "invalid" }));
        await Expect(401, Call("accounts/login", new Credentials(legacy.Email, password)));
        var race = await Task.WhenAll(Call("accounts/signup", signup),
            Call("accounts/signup", signup with { Email = a.ToUpperInvariant() }));
        Assert.Equal(new[] { 201, 409 }, race.Select(r => (int)r.StatusCode).Order());
        Assert.Equal(1, await db.Companies.CountAsync());
        await Expect(401, Call("accounts/login", new Credentials(a, password)));
        await Expect(201, Call("accounts/signup", signup with { Email = b, Kind = AccountKind.Independent, Document = "52998224725" }));
        await db.Memberships.Where(m => m.User.Email == a).ExecuteUpdateAsync(s =>
            s.SetProperty(m => m.ConfirmationExpiry, DateTimeOffset.UnixEpoch));
        await Expect(400, Call("accounts/confirm", new LinkRequest(mail.Token(a))));
        await Expect(202, Call("accounts/resend", new EmailRequest(a)));
        foreach (var address in new[] { a, b })
        {
            var confirm = new LinkRequest(mail.Token(address));
            await Expect(204, Call("accounts/confirm", confirm));
            await Expect(400, Call("accounts/confirm", confirm));
        }
        await Expect(401, Call("accounts/login", new Credentials(a, "invalid")));
        string first = await Login(a, password), second = await Login(b, password);
        await Expect(200, Call("me", bearer: first));
        await Expect(401, Call("me", bearer: first + "x"));
        var member = await db.Memberships.AsNoTracking().Include(m => m.User).SingleAsync(m => m.User.Email == a);
        var expired = app.Services.GetRequiredService<AccountSettings>().Issue(member, DateTimeOffset.UtcNow.AddHours(-1));
        await Expect(401, Call("me", bearer: expired));
        http.DefaultRequestHeaders.Add("Cookie", "auth_token=" + first);
        await Expect(401, Call("me"));
        var truck = new
        {
            plate = "abc-1234",
            category = "Test",
            body = 0,
            heightCm = 350,
            averageSpeedKph = 65,
            capacityKg = 5000,
            capacityCubicMeters = 22,
            refrigerated = true
        };
        var v = await Ok(Call("vehicles", truck, first));
        var path = "vehicles/" + v.GetProperty("id").GetGuid();
        await Expect(409, Call("vehicles", truck with { plate = "ABC1234" }, first));
        await Expect(200, Call("vehicles", truck, second));
        await Expect(400, Call("vehicles", truck with { capacityKg = 0 }, first));
        await Expect(404, Call(path, truck, second, HttpMethod.Put));
        await Expect(200, Call(path, truck with { heightCm = 360 }, first, HttpMethod.Put));
        await Expect(404, Call(path, bearer: second, method: HttpMethod.Delete));
        Assert.Equal(1, (await Ok(Call("vehicles", bearer: first))).GetArrayLength());
        var cargo = new { name = "Fruit", category = 0 };
        await Expect(400, Call("cargo", new { cargo.name, cargo.category, companyId = Guid.NewGuid() }, first));
        var c = await Ok(Call("cargo", cargo, first));
        var cid = c.GetProperty("id").GetGuid();
        Assert.Equal(0, (await Ok(Call("cargo", bearer: second))).GetArrayLength());
        await Expect(404, Call("cargo/" + cid, cargo, second, HttpMethod.Put));
        var edit = new { cargo.name, cargo.category, profile = Registration.Defaults(CargoCategory.Livestock) };
        await Expect(200, Call("cargo/" + cid, edit, first, HttpMethod.Put));
        var trip = new
        {
            cargoId = cid,
            widthCm = 240,
            lengthCm = 900,
            grossWeightKg = 14000,
            currentWeightKg = 9200,
            highVehicle = true,
            origin = new { latitude = 1, longitude = 1 },
            destination = new { latitude = 1, longitude = 2 },
            planned = DateTimeOffset.UtcNow,
            withStops = true
        };
        var analysis = await Ok(Call(path + "/analysis-input", trip, first));
        Assert.Equal(360, analysis.GetProperty("truck").GetProperty("heightCm").GetInt32());
        Assert.Equal(30, analysis.GetProperty("cargo").GetProperty("upperTemperatureLimitCelsius").GetDecimal());
        Assert.Equal(10, analysis.GetProperty("dailyHours").GetInt32());
        await Expect(200, Call(path, bearer: first, method: HttpMethod.Delete));
        await Expect(404, Call(path + "/analysis-input", trip, first));
        await db.Users.Where(u => u.Email == b).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Driver));
        await Expect(403, Call("vehicles", bearer: second));
        await Expect(403, Call("cargo", cargo, second));
        await Expect(202, Call("accounts/recover", new EmailRequest("unknown@example.invalid")));
        await Expect(202, Call("accounts/recover", new EmailRequest(a)));
        string changed = Guid.NewGuid().ToString();
        var reset = new ResetRequest(mail.Token(a), changed);
        await db.Memberships.Where(m => m.UserId == member.UserId).ExecuteUpdateAsync(s =>
            s.SetProperty(m => m.ResetExpiry, DateTimeOffset.UnixEpoch));
        await Expect(400, Call("accounts/reset", reset));
        await Expect(202, Call("accounts/recover", new EmailRequest(a)));
        reset = new(mail.Token(a), changed);
        var resets = await Task.WhenAll(Call("accounts/reset", reset), Call("accounts/reset", reset));
        Assert.Equal(new[] { 204, 400 }, resets.Select(r => (int)r.StatusCode).Order());
        await Expect(401, Call("me", bearer: first));
        await Expect(401, Call("accounts/login", new Credentials(a, password)));
        first = await Login(a, changed);
        await db.Memberships.Where(m => m.UserId == member.UserId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Active, false));
        await Expect(403, Call("accounts/login", new Credentials(a, changed)));
        await Expect(401, Call("me", bearer: first));
        await db.Memberships.Where(m => m.UserId == member.UserId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Active, true));
        await Expect(401, Call("me", bearer: first));
        await app.StopAsync();
    }
}
