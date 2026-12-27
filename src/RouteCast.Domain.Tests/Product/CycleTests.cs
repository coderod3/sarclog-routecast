using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Npgsql;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Pavement;
using RouteCast.Api.Planning;
using RouteCast.Api.Providers;
using RouteCast.Api.Weather;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Tests.Registry;
using RouteCast.Domain.Tests.Weather;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Product;

public partial class CycleTests(ITestOutputHelper log)
{
    private sealed class ScaleFact : FactAttribute
    {
        public ScaleFact()
        {
            if (Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET") == null ||
                Environment.GetEnvironmentVariable("ROUTECAST_SCALE") != "1") Skip = "Requires PostgreSQL and ROUTECAST_SCALE=1.";
        }
    }

    private sealed class Product : IAsyncDisposable
    {
        public required WebApplication App;
        public required HttpClient Http;
        public required TestClock Clock;
        public required ProviderSimulator World;
        public required RegistryTests.Mailbox Mail;
        private string schema = "";
        private (string, string)[] settings = [];

        public static async Task<Product> Start(string schema, TestClock clock, params (string, string)[] settings)
        {
            var host = Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET")!;
            Assert.Matches(@"^/tmp/routecast-test-[A-Za-z0-9]{8}$", host);
            await using var admin = new NpgsqlConnection($"Host={host};Database=routecast_test;Username={Environment.UserName};Pooling=false");
            await admin.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin);
            await command.ExecuteNonQueryAsync();
            return await Host(schema, clock, new(clock), new(), settings);
        }

        private static async Task<Product> Host(string schema, TestClock clock, ProviderSimulator world,
            RegistryTests.Mailbox mail, (string, string)[] settings)
        {
            var cs = new NpgsqlConnectionStringBuilder
            {
                Host = Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET"),
                Database = "routecast_test",
                Username = Environment.UserName,
                SearchPath = schema + ",public",
                MaxPoolSize = 20
            };
            var builder = RegistryTests.TestHost(cs.ConnectionString, [("HereMaps:ApiKey", "fixture"),
                ("VisualCrossing:ApiKey", "fixture"), ("Pavement:Valhalla:IntervalMs", "0"), .. settings]);
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddSingleton<IEmailSender>(mail);
            builder.Services.AddSingleton<IHttpMessageHandlerBuilderFilter>(world);
            var app = builder.Build();
            app.UseRegistryGuard();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapRegistry();
            await using (var scope = app.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<RouteCastDbContext>().Database.MigrateAsync();
            await app.StartAsync();
            return new()
            {
                App = app,
                Clock = clock,
                World = world,
                Mail = mail,
                schema = schema,
                settings = settings,
                Http = new() { BaseAddress = new(app.Urls.Single() + "/api/registry/"), Timeout = TimeSpan.FromMinutes(2) }
            };
        }

        public async Task<Product> Restart()
        {
            await DisposeAsync();
            return await Host(schema, Clock, World, Mail, settings);
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }

        public async Task<(int Status, JsonElement Body)> Send(string path, string? token = null, object? body = null, HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? (body == null ? HttpMethod.Get : HttpMethod.Post), path);
            if (body != null) request.Content = JsonContent.Create(body);
            if (token != null) request.Headers.Authorization = new("Bearer", token);
            using var response = await Http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonSerializer.Deserialize<JsonElement>(text) : default);
        }

        public async Task<JsonElement> Ok(string path, string? token = null, object? body = null, HttpMethod? method = null)
        {
            var (status, answer) = await Send(path, token, body, method);
            Assert.True(status is 200 or 201 or 204, $"{path} {status} {answer}");
            return answer;
        }

        public async Task Work()
        {
            var worker = App.Services.GetRequiredService<Dispatcher>();
            await worker.Tick(WorkLane.Analysis, default);
            await worker.Tick(WorkLane.Delivery, default);
        }

        public async Task<T> Query<T>(Func<RouteCastDbContext, Task<T>> query)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await query(scope.ServiceProvider.GetRequiredService<RouteCastDbContext>());
        }
    }

    private const string Password = "fixture-password-123";
    private static TestClock Clock()
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-3);
        return new(now.AddTicks(-(now.Ticks % 10)));
    }

    private static async Task<(string Manager, string Driver, Draft Trip)> Company(Product p, double degrees)
    {
        const string owner = "manager@example.invalid", guest = "driver@example.invalid";
        await p.Ok("accounts/signup", body: new Signup("Fixture", owner, Password, AccountKind.Company, "12ABC34501DE35", true, true));
        await p.Ok("accounts/confirm", body: new LinkRequest(p.Mail.Token(owner)));
        async Task<string> Login(string email) =>
            (await p.Ok("accounts/login", body: new Credentials(email, Password))).GetProperty("accessToken").GetString()!;
        var manager = await Login(owner);
        await p.Query(db => db.Companies.ExecuteUpdateAsync(s => s.SetProperty(c => c.Plan, "Intermediate")));
        var driver = (await p.Ok("users/invite", manager, new Invite(guest, UserRole.Driver))).GetProperty("userId").GetGuid();
        await p.Ok("accounts/accept", body: new AcceptInvite(p.Mail.Token(guest), "Fixture", Password, true, true));
        var vehicle = (await p.Ok("vehicles", manager, new
        {
            plate = "ABC1234",
            category = "Fixture",
            body = 1,
            heightCm = 350,
            averageSpeedKph = 60,
            capacityKg = 5000,
            capacityCubicMeters = 25,
            refrigerated = false
        })).GetProperty("id").GetGuid();
        var cargo = (await p.Ok("cargo", manager, new { name = "Fixture", category = 4 })).GetProperty("id").GetGuid();
        return (manager, await Login(guest), new(new("A", -20, -48), new("B", -20, -48 + degrees), vehicle, cargo, driver, 4000,
            240, 900, 14000, 9500, false, false, p.Clock.Now.AddHours(48)));
    }

    private static JsonElement Planned(JsonElement report) => report.GetProperty("routes")[0].GetProperty("options")
        .EnumerateArray().Single(o => o.GetProperty("shift").GetString() == "00:00:00");

    [RegistryTests.PostgresFact]
    public async Task AnalysisSurvivesRestartAndCompletesTheTrip()
    {
        var p = await Product.Start("cycle_test", Clock());
        try
        {
            var (manager, driver, trip) = await Company(p, 2);
            manager = (await p.Ok("session", manager, new { })).GetProperty("accessToken").GetString()!;
            Assert.Equal(400, (await p.Send("product/journey", manager, new { dailyHours = 13, meal = false }, HttpMethod.Put)).Status);
            await p.Ok("product/journey", manager, new { dailyHours = 9, meal = true }, HttpMethod.Put);
            Assert.Equal(9, (await p.Ok("product/catalog", manager)).GetProperty("dailyHours").GetInt32());
            var id = (await p.Ok("plans", manager, trip)).GetProperty("id").GetGuid();
            string plan = $"plans/{id}";

            p.World.WeatherDown = true;
            p.World.HereMap = p.World.Valhalla = HttpStatusCode.TooManyRequests;
            var first = await p.Ok(plan + "/analyze", manager, new Calculation(1, Guid.NewGuid()));
            var report = await p.Ok($"{plan}/analyses/{first.GetProperty("analysisId").GetGuid()}/report", manager);
            var option = Planned(report);
            Assert.False(option.GetProperty("approvable").GetBoolean());
            Assert.True(option.GetProperty("recoverable").GetBoolean());
            Assert.Contains("pavimentação", option.GetProperty("missing").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(409, (await p.Send(plan + "/approve", manager, new Decision(2, option.GetProperty("id").GetGuid(), true, true))).Status);

            var idle = await p.Ok(plan + "/refresh", manager, new Calculation(2, Guid.NewGuid()));
            Assert.Equal(first.ToString(), idle.ToString());

            p.World.WeatherDown = false;
            p.World.Valhalla = HttpStatusCode.OK;
            p.Clock.Now = p.Clock.Now.AddMinutes(11);
            var second = await p.Ok(plan + "/refresh", manager, new Calculation(2, Guid.NewGuid()));
            var analysis = second.GetProperty("analysisId").GetGuid();
            Assert.Equal(1, p.World.Calls["router.hereapi.com"]);
            Assert.Equal(1, (await p.Ok("plans/usage", manager)).GetProperty("used").GetInt32());
            report = await p.Ok($"{plan}/analyses/{analysis}/report", manager);
            option = Planned(report);
            var detail = await p.Ok($"{plan}/options/{option.GetProperty("id").GetGuid()}", manager);
            Assert.True(option.GetProperty("approvable").GetBoolean(), detail.GetProperty("itinerary")[0].GetProperty("road").ToString());
            Assert.Equal(100, option.GetProperty("roadPercent").GetDouble());
            Assert.Contains("Valhalla", report.GetProperty("diagnostics").GetProperty("pavement").GetString());
            var choice = option.GetProperty("id").GetGuid();
            var before = await p.Ok($"{plan}/options/{choice}", manager);
            Assert.Equal("Visual Crossing", before.GetProperty("sources")[0].GetString());

            var weatherCalls = p.World.Calls["weather.visualcrossing.com"];
            p = await p.Restart();
            Assert.Equal(before.ToString(), (await p.Ok($"{plan}/options/{choice}", manager)).ToString());
            await p.Ok(plan + "/refresh", manager, new Calculation(3, Guid.NewGuid()));
            Assert.Equal(analysis, (await p.Ok(plan, manager)).GetProperty("latest").GetGuid());
            Assert.Equal(weatherCalls, p.World.Calls["weather.visualcrossing.com"]);
            var latest = (await p.Ok(plan, manager)).GetProperty("latest").GetGuid();
            choice = Planned(await p.Ok($"{plan}/analyses/{latest}/report", manager)).GetProperty("id").GetGuid();
            await p.Ok(plan + "/approve", manager, new Decision(3, choice, true, true));
            await p.Ok(plan + "/share", manager, new ShareTrip(4, trip.DriverId));

            p.World.Rain = 80;
            p.Clock.Now = p.Clock.Now.AddHours(6).AddMinutes(1);
            await p.Work();
            var alert = await p.Ok(plan, manager);
            Assert.Equal((int)PlanStatus.Alert, alert.GetProperty("status").GetInt32());
            Assert.Equal("A", Assert.Single((await p.Ok("inbox", manager)).EnumerateArray()).GetProperty("from").GetString());
            Assert.Single((await p.Ok("product/recent?status=3", manager)).EnumerateArray());
            Assert.Empty((await p.Ok("product/recent?status=0&status=1", manager)).EnumerateArray());
            Assert.Equal("B", Assert.Single((await p.Ok("trips", driver)).EnumerateArray()).GetProperty("to").GetString());
            p.World.Rain = 0;
            p.Clock.Now = p.Clock.Now.AddMinutes(31);
            await p.Ok(plan + "/reschedule", manager,
                new Reschedule(alert.GetProperty("version").GetInt64(), Guid.NewGuid(), trip.Target.AddHours(8), true, true));
            Assert.Equal((int)PlanStatus.Scheduled, (await p.Ok(plan, manager)).GetProperty("status").GetInt32());
            Assert.Equal(1, p.World.Calls["router.hereapi.com"]);

            var shared = await p.Ok($"trips/{id}", driver);
            p.Clock.Now = shared.GetProperty("option").GetProperty("departure").GetDateTimeOffset();
            await p.Ok($"trips/{id}/start", driver, new StartTrip(shared.GetProperty("operation").GetProperty("version").GetInt64(), true));
            await p.Ok($"trips/{id}/finish", driver, new { });
            Assert.Equal((int)PlanStatus.Completed, (await p.Ok(plan, manager)).GetProperty("status").GetInt32());

            Assert.Equal("A", Assert.Single((await p.Ok("history", manager)).EnumerateArray())
                .GetProperty("draft").GetProperty("origin").GetProperty("label").GetString());

            await p.Query(async db =>
            {
                db.Add(ForecastRecord.From("Unused", new(0, 0, .05m), new(new Dictionary<DateTimeOffset, ForecastHour>()), p.Clock.Now.AddDays(-3)));
                return await db.SaveChangesAsync();
            });
            p.Clock.Now = p.Clock.Now.AddDays(3);
            var referenced = await p.Query(db => db.Set<ForecastEvidence>().Where(e => e.ForecastId != null).Select(e => e.ForecastId).Distinct().CountAsync());
            await p.App.Services.CreateScope().ServiceProvider.GetRequiredService<Maintenance>().Run(default);
            Assert.Equal(referenced, await p.Query(db => db.Set<ForecastRecord>().CountAsync()));
            Assert.Equal(before.ToString(), (await p.Ok($"{plan}/options/{before.GetProperty("option").GetProperty("id").GetGuid()}", manager)).ToString());
        }
        finally { await p.DisposeAsync(); }
    }

    [RegistryTests.PostgresFact]
    public async Task QuotaIsSharedAndResetsEachDay()
    {
        await using var p = await Product.Start("quota_test", Clock(), ("Quota:Weather:Records", "100"), ("Quota:Weather:Requests", "50"));
        var quota = p.App.Services.GetRequiredService<IApiQuota>();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => quota.ReserveAsync(ApiService.Weather, 20, default)));
        Assert.Equal(5, attempts.Count(x => x));
        var used = await quota.ReadAsync(ApiService.Weather, default);
        Assert.Equal((5, 100), (used.Requests, used.Records));
        await quota.ConfirmAsync(ApiService.Weather, p.Clock.Now, 20, 5, default);
        Assert.Equal(new QuotaUsage(5, 85, 5), await quota.ReadAsync(ApiService.Weather, default));
        Assert.False(await quota.ReserveAsync(ApiService.Weather, 20, default));
        Assert.True(await quota.ReserveAsync(ApiService.Weather, 15, default));
        p.Clock.Now = quota.ResetUtc;
        Assert.True(await quota.ReserveAsync(ApiService.Weather, 100, default));

        var store = p.App.Services.GetRequiredService<IPavementStore>();
        PavementPiece[] mixed = [new(0, .4, true, false, "a"), new(.4, 1, null, false, "Gap")], paved = [new(0, 1, true, false, "a")];
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => store.SaveAsync(new Dictionary<string, PavementPiece[]> { ["x"] = mixed, ["y"] = paved }, default)));
        Assert.Equal(mixed, (await store.LoadAsync(["x", "z"], default))["x"]);
        p.Clock.Now = p.Clock.Now.AddDays(2);
        Assert.Equal(["y"], (await store.LoadAsync(["x", "y"], default)).Keys);
    }

    [ScaleFact]
    public async Task LongestSupportedAnalysisStaysWithinFifteenSeconds()
    {
        await using var p = await Product.Start("latency_test", Clock(), ("Pavement:Valhalla:Concurrency", "6"));
        var (manager, _, trip) = await Company(p, 1);
        p.World.Realistic = true;
        p.World.HereMap = HttpStatusCode.TooManyRequests;
        var times = new List<double>();
        const double degrees = 1500 / 104.5;
        for (int i = 0; i < 4; i++)
        {
            var draft = trip with { Origin = new("A", -20 - i, -55), Destination = new("B", -20 - i, -55 + degrees) };
            var id = (await p.Ok("plans", manager, draft)).GetProperty("id").GetGuid();
            var timer = Stopwatch.StartNew();
            var result = await p.Ok($"plans/{id}/analyze", manager, new Calculation(1, Guid.NewGuid()));
            var total = timer.Elapsed.TotalSeconds;
            var url = $"plans/{id}/analyses/{result.GetProperty("analysisId").GetGuid()}/report";
            var report = await p.Ok(url, manager);
            times.Add(timer.Elapsed.TotalSeconds);
            var d = report.GetProperty("diagnostics");
            var option = Planned(report);
            log.WriteLine($"total={times[^1]:F1}s analyze={total:F1}s engine={d.GetProperty("milliseconds")}ms meters={report.GetProperty("routes")[0].GetProperty("meters")} " +
                $"cells={d.GetProperty("cells")} samples={d.GetProperty("samples")} weather={option.GetProperty("weatherPercent")} road={option.GetProperty("roadPercent")} {d.GetProperty("pavement")}");
            Assert.Equal(3, report.GetProperty("routes").GetArrayLength());
            Assert.All(report.GetProperty("routes").EnumerateArray().SelectMany(r => r.GetProperty("options").EnumerateArray()),
                o => Assert.Equal((100d, 100d), (o.GetProperty("weatherPercent").GetDouble(), o.GetProperty("roadPercent").GetDouble())));
            Assert.All(report.GetProperty("routes").EnumerateArray(), r => Assert.Equal(13, r.GetProperty("options").GetArrayLength()));
        }
        log.WriteLine(string.Join(" ", p.World.Calls.Select(c => $"{c.Key}={c.Value}")));
        Assert.True(times.Max() <= 15, $"Slowest analysis: {times.Max():F1} s");
    }
}
