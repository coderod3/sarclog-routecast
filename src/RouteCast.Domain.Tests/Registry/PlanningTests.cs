using RouteCast.Demo;
using RouteCast.Api.Planning;
using RouteCast.Api.Weather;
using RouteCast.Api.Analysis;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Routing;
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
using RouteCast.Api.Data;
using RouteCast.Api.Data.Config;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Registry;

public partial class RegistryTests
{
    private class WeatherFailure : IHourlyProvider
    {
        public string Name => "Synthetic";
        public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct) =>
            Task.FromResult(ForecastWindow.Failed(ForecastError.Unavailable));
    }

    private class EngineSpy() : SyntheticEngine(TimeProvider.System)
    {
        public int Calls;
        public bool Fail, Missing;
        public TaskCompletionSource? Hold;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task<AnalysisReport> Run(AnalysisInput input, Itinerary[]? saved, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (Fail) throw new HttpRequestException();
            if (Hold != null)
            {
                Entered.TrySetResult();
                await Hold.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            if (Missing)
            {
                var simulated = new SyntheticSource(TimeProvider.System);
                using var empty = new ForecastCache(new WeatherFailure(), TimeProvider.System);
                return await Fixtures.Analysis(simulated, simulated, empty).AnalyzeAsync(input, DateTimeOffset.UtcNow, ct);
            }
            return await base.Run(input, saved, ct);
        }
    }

    [PostgresFact]
    public async Task PlanningHttpLifecycle()
    {
        var socket = Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET")!;
        Assert.Matches(@"^/tmp/routecast-test-[A-Za-z0-9]{8}$", socket);
        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = socket,
            Database = "routecast_test",
            Username = Environment.UserName,
            Pooling = false,
            SearchPath = "planning_test,public"
        };
        var builder = TestHost(cs.ConnectionString);
        var mail = new Mailbox();
        builder.Services.AddSingleton<IEmailSender>(mail);
        var spy = new EngineSpy();
        builder.Services.AddSingleton<IAnalysisEngine>(spy);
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
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA planning_test");
        await db.GetService<IMigrator>().MigrateAsync("20260823200041_InitialCreate");
        await db.Database.MigrateAsync();
        string password = Guid.NewGuid().ToString();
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
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.RequestMessage!.RequestUri!.AbsolutePath} {(int)response.StatusCode}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task<string> Login(string email, string pass) =>
            (await Ok(Call("accounts/login", new Credentials(email, pass)))).GetProperty("accessToken").GetString()!;
        async Task Expect(int status, Task<HttpResponseMessage> task)
        {
            using var res = await task;
            Assert.Equal(status, (int)res.StatusCode);
        }
        async Task<string> Create(string address)
        {
            await Expect(201, Call("accounts/signup", new Signup("Fixture", address, password,
                AccountKind.Company, "12ABC34501DE35", true, true)));
            await Expect(204, Call("accounts/confirm", new LinkRequest(mail.Token(address))));
            return await Login(address, password);
        }
        const string owner = "manager@example.invalid", guest = "driver@example.invalid";
        var manager = await Create(owner);
        var foreign = await Create("other@example.invalid");
        var company = await db.Memberships.AsNoTracking().SingleAsync(m => m.User.Email == owner);
        async Task SetPlan(string tier) => await db.Companies.Where(x => x.Id == company.CompanyId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Plan, tier));
        Task<JsonElement> Get(string path) => Ok(Call(path, bearer: manager));
        Task<JsonElement> Post(string path, object input) => Ok(Call(path, input, manager));
        var invite = new Invite(guest, UserRole.Driver);
        await Expect(409, Call("users/invite", new Invite(owner, UserRole.Driver), foreign));
        var driverId = (await Post("users/invite", invite)).GetProperty("userId").GetGuid();
        var accept = new AcceptInvite(mail.Token(guest), "Fixture", password, true, true);
        await db.Memberships.Where(m => m.UserId == driverId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.InvitationExpiry, DateTimeOffset.UnixEpoch));
        await Expect(400, Call("accounts/accept", accept));
        await Post("users/invite", invite);
        accept = accept with { Token = mail.Token(guest) };
        await Expect(204, Call("accounts/accept", accept));
        await Expect(400, Call("accounts/accept", accept));
        var driver = await Login(guest, password);
        await Expect(403, Call("users", bearer: driver));
        Assert.Equal(2, (await Get("users")).GetArrayLength());
        var vehicle = (await Post("vehicles", new
        {
            plate = "ABC1234",
            category = "Fixture",
            body = 1,
            heightCm = 350,
            averageSpeedKph = 60,
            capacityKg = 5000,
            capacityCubicMeters = 25,
            refrigerated = false
        }))
            .GetProperty("id").GetGuid();
        var cargo = (await Post("cargo", new { name = "Fixture", category = 2 })).GetProperty("id").GetGuid();
        var now = DateTimeOffset.UtcNow;
        var draft = new Draft(new("A", 0, 0), new("B", 0, 3), vehicle, cargo, driverId, 4000,
            240, 900, 14000, 9500, false, true, now.AddDays(3));
        await Expect(400, Call("plans", draft with { LoadKg = 6000 }, manager));
        await Expect(400, Call("plans", draft with { VolumeM3 = 26 }, manager));
        await Expect(400, Call("plans", draft, foreign));
        await Expect(403, Call("plans", draft, driver));
        async Task<string> New(Draft d) => "plans/" + (await Post("plans", d)).GetProperty("id").GetGuid();
        var path = await New(draft);
        await Expect(404, Call(path, bearer: foreign));
        var calculate = new Calculation(1, Guid.NewGuid());
        spy.Fail = true;
        await Expect(502, Call(path + "/analyze", calculate, manager));
        Assert.Equal("RoutingFailed", (await Get(path)).GetProperty("failure").GetString());
        Assert.Equal(0, (await Get("plans/usage")).GetProperty("reserved").GetInt32());
        spy.Fail = false;
        var result = await Post(path + "/analyze", calculate);
        var analysisId = result.GetProperty("analysisId").GetGuid();
        Assert.Equal(analysisId, (await Post(path + "/analyze", calculate)).GetProperty("analysisId").GetGuid());
        Assert.Equal(2, spy.Calls);
        var analysis = path + "/analyses/" + analysisId;
        var detail = await Get(analysis);
        Assert.Equal(3, detail.GetProperty("alternatives").GetArrayLength());
        var options = detail.GetProperty("options").EnumerateArray().ToArray();
        Assert.Equal(21, options.Length);
        Assert.Contains(options, o => o.GetProperty("recommended").GetBoolean());
        var critical = options.First(o => o.GetProperty("comparable").GetBoolean() && o.GetProperty("level").GetInt32() == 3);
        var choice = critical.GetProperty("id").GetGuid();
        var itinerary = path + "/options/" + choice;
        var before = await Get(itinerary);
        Assert.True(before.GetProperty("stops").GetArrayLength() > 0);
        Assert.True(before.GetProperty("itinerary")[0].GetProperty("weather").GetArrayLength() > 0);
        foreach (var url in new[] { path, analysis, itinerary, path + "/analyses" })
            await Expect(404, Call(url, bearer: foreign));
        var approve = new Decision(2, choice, true, true, true);
        await Expect(409, Call(path + "/approve", approve, manager));
        await SetPlan("Intermediate");
        await Expect(409, Call(path + "/approve", approve with { AcceptCritical = false }, manager));
        await Expect(409, Call(path + "/approve", approve with { Rested = false }, manager));
        await Expect(404, Call(path + "/approve", approve, foreign));
        await Expect(403, Call(path + "/approve", approve, driver));
        await Post(path + "/approve", approve);
        Assert.Equal(1, (await Get("plans?status=Scheduled&risk=Critical")).GetArrayLength());
        await Expect(409, Call(path + "?version=3", draft, manager, HttpMethod.Put));
        var move = new Reschedule(3, Guid.NewGuid(), draft.Target.AddDays(1), true, true, true);
        await Expect(409, Call(path + "/reschedule", move with { Key = Guid.NewGuid(), Target = now.AddDays(28) }, manager));
        Assert.Equal(choice, (await Get(path)).GetProperty("approved").GetGuid());
        await Post(path + "/reschedule", move);
        var next = (await Get(path)).GetProperty("approved").GetGuid();
        Assert.NotEqual(choice, next);
        var after = await Get(path + "/options/" + next);
        Assert.Equal(before.GetProperty("digest").GetString(), after.GetProperty("digest").GetString());
        Assert.Equal(2, (await Get(path + "/analyses")).GetArrayLength());
        Assert.Equal(1, (await Get("plans/usage")).GetProperty("used").GetInt32());
        var future = await New(draft with { Target = now.AddDays(30) });
        await Expect(202, Call(future + "/analyze", calculate, manager));
        Assert.Equal("AwaitForecast", (await Get(future)).GetProperty("intent").GetString());
        var shortTrip = draft with { Destination = new("B", 0, .02), WithStops = false };
        await SetPlan("Free");
        for (int i = 0; i < 3; i++) await Post(await New(shortTrip) + "/analyze", calculate);
        var one = await New(shortTrip);
        var two = await New(shortTrip);
        spy.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = Call(one + "/analyze", calculate, manager);
        await spy.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Expect(409, Call(two + "/analyze", calculate, manager));
        await Expect(409, Call(one + "/analyze", calculate, manager));
        await Expect(200, Call(one + "?version=1", shortTrip, manager, HttpMethod.Put));
        spy.Hold.SetResult();
        await Expect(409, running);
        spy.Hold = null;
        var race = await Task.WhenAll(Call(one + "/analyze", new Calculation(2, Guid.NewGuid()), manager),
            Call(two + "/analyze", calculate, manager));
        Assert.Equal(new[] { 200, 409 }, race.Select(x => (int)x.StatusCode).Order());
        Assert.Equal(5, (await Get("plans/usage")).GetProperty("used").GetInt32());
        await SetPlan("Intermediate");
        var partial = await New(shortTrip);
        spy.Missing = true;
        var incomplete = await Post(partial + "/analyze", calculate);
        spy.Missing = false;
        var partialOptions = (await Get(partial + "/analyses/" + incomplete.GetProperty("analysisId").GetGuid()))
            .GetProperty("options");
        Assert.All(partialOptions.EnumerateArray(), o =>
        {
            Assert.False(o.GetProperty("recommended").GetBoolean());
            Assert.False(o.GetProperty("comparable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, o.GetProperty("riskIndex").ValueKind);
        });
        await Expect(409, Call(partial + "/approve", approve with
        { OptionId = partialOptions[0].GetProperty("id").GetGuid() }, manager));
        var complete = await Post(partial + "/analyze", new Calculation(2, Guid.NewGuid()));
        Assert.Equal(6, (await Get("plans/usage")).GetProperty("used").GetInt32());
        var completeOptions = await Get(partial + "/analyses/" + complete.GetProperty("analysisId").GetGuid());
        var competing = approve with { Version = 3, OptionId = completeOptions.GetProperty("options")[0].GetProperty("id").GetGuid() };
        var decisions = await Task.WhenAll(Call(partial + "/approve", competing, manager),
            Call(partial + "/cancel?version=3", new { }, manager));
        Assert.Single(decisions, r => r.IsSuccessStatusCode);
        Assert.Single(decisions, r => r.StatusCode == HttpStatusCode.Conflict);
        var expiredPlan = await New(shortTrip);
        var month = (await Get("plans/usage")).GetProperty("month").GetInt32();
        db.Add(new AnalysisOperation
        {
            CompanyId = company.CompanyId,
            PlanId = Guid.Parse(expiredPlan[6..]),
            Key = Guid.NewGuid(),
            Expires = now.AddMinutes(-1),
            Month = month,
            Reserved = true,
            Version = 1
        });
        await db.SaveChangesAsync();
        Assert.Equal(0, (await Get("plans/usage")).GetProperty("reserved").GetInt32());
        await Post(expiredPlan + "/analyze", calculate);
        for (int i = 7; i < 50; i++)
        {
            var seed = new PlannedRoute
            {
                CompanyId = company.CompanyId,
                VehicleId = vehicle,
                CargoId = cargo,
                DriverId = driverId,
                Target = now,
                Status = PlanStatus.Cancelled,
                Draft = JsonSerializer.Serialize(shortTrip)
            };
            db.Add(seed);
            db.Add(new MonthlyUsage { PlanId = seed.Id, Month = month, CompanyId = company.CompanyId });
        }
        await db.SaveChangesAsync();
        var extra = await New(shortTrip);
        await Expect(409, Call(extra + "/analyze", calculate, manager));
        await SetPlan("Scalable");
        await Post(extra + "/analyze", calculate);
        Assert.Equal(1, (await Get("plans/usage")).GetProperty("excess").GetInt32());
        var vehiclePath = "vehicles/" + vehicle;
        var warning = await Call(vehiclePath, bearer: manager, method: HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.Conflict, warning.StatusCode);
        var confirmation = (await warning.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmation").GetString();
        var extraId = (await Get(extra)).GetProperty("latest").GetGuid();
        var extraChoice = (await Get(extra + "/analyses/" + extraId)).GetProperty("options")[0].GetProperty("id").GetGuid();
        var concurrent = await Task.WhenAll(Call(vehiclePath + "?confirmation=" + confirmation,
            bearer: manager, method: HttpMethod.Delete), Call(extra + "/approve", approve with { OptionId = extraChoice }, manager));
        Assert.Single(concurrent, x => x.IsSuccessStatusCode);
        Assert.Single(concurrent, x => x.StatusCode == HttpStatusCode.Conflict);
        if (!concurrent[0].IsSuccessStatusCode)
        {
            var current = (await concurrent[0].Content.ReadFromJsonAsync<JsonElement>()).GetProperty("confirmation").GetString();
            await Expect(200, Call(vehiclePath + "?confirmation=" + current, bearer: manager, method: HttpMethod.Delete));
        }
        await Expect(409, Call(path + "/reschedule", move with { Key = Guid.NewGuid(), Version = 4 }, manager));
        await Expect(404, Call(path + "/cancel?version=4", new { }, foreign));
        await Expect(204, Call(path + "/cancel?version=4", new { }, manager));
        await Expect(204, Call(path + "/cancel?version=4", new { }, manager));
        Assert.Equal(3, (await Get(path)).GetProperty("events").GetArrayLength());
        await Get(itinerary);
        await Expect(204, Call("users/" + driverId, new EditUser(UserRole.Manager, true), manager, HttpMethod.Put));
        await Expect(401, Call("me", bearer: driver));
        var other = await Login(guest, password);
        var demote = new EditUser(UserRole.Driver, true);
        var edits = await Task.WhenAll(Call("users/" + driverId, demote, other, HttpMethod.Put),
            Call("users/" + company.UserId, demote, manager, HttpMethod.Put));
        Assert.Equal(new[] { 204, 409 }, edits.Select(x => (int)x.StatusCode).Order());
        var remaining = await db.Memberships.Where(m => m.CompanyId == company.CompanyId && m.User.Role == UserRole.Manager)
            .Select(m => m.User.Email).SingleAsync();
        await app.StopAsync();
        var reload = TestHost(cs.ConnectionString);
        await using var host = reload.Build();
        host.UseRouting();
        host.UseRegistryGuard();
        host.UseAuthentication();
        host.UseAuthorization();
        host.MapRegistry();
        await host.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single() + "/api/registry/") };
        var login = await Ok(client.PostAsJsonAsync("accounts/login", new Credentials(remaining, password)));
        client.DefaultRequestHeaders.Authorization = new("Bearer", login.GetProperty("accessToken").GetString());
        var reloaded = await Ok(client.GetAsync(itinerary));
        Assert.Equal(before.GetProperty("digest").GetString(), reloaded.GetProperty("digest").GetString());
        await host.StopAsync();
        await using var restarted = new RouteCastDbContext(new DbContextOptionsBuilder<RouteCastDbContext>()
            .UseRouteCast(cs.ConnectionString).Options);
        Assert.Equal(PlanStatus.Cancelled, (await restarted.Set<PlannedRoute>().SingleAsync(p => p.Approved == next)).Status);
        Assert.Equal(51, await restarted.Set<MonthlyUsage>().CountAsync());
        var wrongTenant = await restarted.Memberships.Where(m => m.CompanyId != company.CompanyId)
            .Select(m => m.CompanyId).FirstAsync();
        restarted.Add(new MonthlyUsage { PlanId = Guid.Parse(path[6..]), CompanyId = wrongTenant, Month = month });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => restarted.SaveChangesAsync());
        Assert.Equal("23503", Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }
}
