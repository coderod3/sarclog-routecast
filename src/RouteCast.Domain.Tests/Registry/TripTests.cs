using Hangfire;
using RouteCast.Demo;
using RouteCast.Domain.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Tests.Weather;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Domain.Registry;
using Xunit;
using Xunit.Abstractions;

namespace RouteCast.Domain.Tests.Registry;

public partial class RegistryTests
{
    private sealed class Transport : INotificationTransport
    {
        public ConcurrentBag<Guid> Accepted = [];
        public Acceptance PushResult = Acceptance.Unavailable;
        public Acceptance EmailResult = Acceptance.Accepted;
        public Task<Acceptance> Push(Notification item, CancellationToken ct)
        {
            if (PushResult == Acceptance.Accepted) Accepted.Add(item.Key);
            return Task.FromResult(PushResult);
        }
        public Task<Acceptance> Email(Notification item, CancellationToken ct)
        {
            if (EmailResult == Acceptance.Accepted) Accepted.Add(item.Key);
            return Task.FromResult(EmailResult);
        }
    }

    private sealed class Scenario(TestClock time) : IHourlyProvider, IRouteSource
    {
        public bool Storm, Fail;
        public int Routing;
        public TaskCompletionSource? Pause;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "Synthetic";
        public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct)
        {
            Routing++;
            return new SyntheticSource(time).RoutesAsync(input, ct);
        }
        public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            if (Fail) return Task.FromResult(ForecastWindow.Failed(ForecastError.Unavailable));
            var start = time.Now.AddTicks(-(time.Now.Ticks % TimeSpan.TicksPerHour));
            var hours = Enumerable.Range(0, 360).Select(i => start.AddHours(i)).ToDictionary(t => t,
                t => new ForecastHour(t, time.Now, Name, "UTC", Storm ? 80 : 0, 10, 15, 5000, 25));
            return Task.FromResult(new ForecastWindow(hours, start.AddHours(360)));
        }
    }

    private sealed class ScenarioEngine(Scenario source, TestClock time)
        : SyntheticEngine(time)
    {
        public override async Task<AnalysisReport> Run(AnalysisInput input, Itinerary[]? saved, CancellationToken ct)
        {
            if (saved != null && source.Pause != null)
            {
                source.Entered.TrySetResult();
                await source.Pause.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            using var cache = new ForecastCache(source, time);
            return await Fixtures.Analysis(source, new SyntheticSource(time), cache).AnalyzeAsync(input, time.Now, ct, saved);
        }
    }

    [PostgresFact]
    public async Task OperationsHttpLifecycle()
    {
        var socket = Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET")!;
        Assert.Matches(@"^/tmp/routecast-test-[A-Za-z0-9]{8}$", socket);
        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = socket,
            Database = "routecast_test",
            Username = Environment.UserName,
            Pooling = false,
            SearchPath = "operations_test,public"
        };
        var builder = TestHost(cs.ConnectionString);
        var mail = new Mailbox();
        builder.Services.AddSingleton<IEmailSender>(mail);
        var start = DateTimeOffset.UtcNow.AddSeconds(-3);
        var time = new TestClock(start.AddTicks(-(start.Ticks % 10)));
        var weather = new Scenario(time);
        var sink = new Transport();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.AddSingleton<INotificationTransport>(sink);
        builder.Services.AddSingleton<IAnalysisEngine>(new ScenarioEngine(weather, time));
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
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA operations_test");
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
        var now = time.Now;
        var draft = new Draft(new("A", 0, 0), new("B", 0, 3), vehicle, cargo, driverId, 4000,
            240, 900, 14000, 9500, false, true, now.AddHours(48));
        await SetPlan("Intermediate");
        var worker = app.Services.GetRequiredService<Dispatcher>();
        async Task Cycle()
        {
            await worker.Tick(WorkLane.Analysis, CancellationToken.None);
            await worker.Tick(WorkLane.Delivery, CancellationToken.None);
        }
        var id = (await Post("plans", draft)).GetProperty("id").GetGuid();
        string path = $"plans/{id}", trip = $"trips/{id}";
        var result = await Post(path + "/analyze", new Calculation(1, Guid.NewGuid()));
        var report = await Get(path + "/analyses/" + result.GetProperty("analysisId").GetGuid());
        var option = report.GetProperty("options").EnumerateArray().First(o => o.GetProperty("shift").GetString() == "00:00:00");
        var approved = option.GetProperty("id").GetGuid();
        var departure = option.GetProperty("departure").GetDateTimeOffset();
        var digest = report.GetProperty("alternatives")[0].GetProperty("digest").GetString();
        await Post(path + "/approve", new Decision(2, approved, true, true, true));
        await Expect(404, Call(trip, bearer: driver));
        await Expect(403, Call(path + "/share", new ShareTrip(3, driverId), driver));
        await Post(path + "/share", new ShareTrip(3, driverId, guest));
        await Expect(404, Call(trip, bearer: foreign));
        await Expect(404, Call(trip, bearer: manager));
        await Expect(409, Call(trip + "/finish", new { }, driver));
        await Ok(Call("push-simulation?consent=true", new { }, driver, HttpMethod.Put));
        Task<JsonElement> Route() => Ok(Call(trip, bearer: driver));
        var original = await Route();
        Assert.Equal(digest, original.GetProperty("digest").GetString());
        weather.Storm = true;
        time.Now = now.AddHours(6).AddSeconds(1);
        await Task.WhenAll(Cycle(), Cycle());
        var alert = await Get(path);
        Assert.True(alert.GetProperty("status").GetInt32() == (int)PlanStatus.Alert,
            string.Join(",", await db.Set<Work>().Select(w => w.Error).ToArrayAsync()));
        Assert.Equal(4, alert.GetProperty("version").GetInt32());
        Assert.Equal(approved, alert.GetProperty("approved").GetGuid());
        Assert.Single((await Get("inbox")).EnumerateArray());
        await Expect(204, Call(path + "/acknowledge?version=4", new { }, manager));
        await Expect(409, Call(trip + "/start", new StartTrip(4), driver));
        time.Now = now.AddHours(12).AddSeconds(1);
        await Cycle();
        Assert.Single((await Get("inbox")).EnumerateArray());
        weather.Fail = true;
        time.Now = now.AddHours(18).AddSeconds(1);
        await Cycle();
        var stale = await Get(path);
        Assert.True(stale.GetProperty("stale").GetBoolean());
        Assert.Equal((int)PlanStatus.Alert, stale.GetProperty("status").GetInt32());
        weather.Storm = weather.Fail = false;
        time.Now = time.Now.AddMinutes(2);
        await Cycle();
        Assert.Equal((int)PlanStatus.Scheduled, (await Get(path)).GetProperty("status").GetInt32());
        Assert.Equal(2, (await Get("inbox")).GetArrayLength());
        weather.Storm = true;
        time.Now = now.AddHours(24).AddSeconds(1);
        await Cycle();
        var version = (await Get(path)).GetProperty("version").GetInt64();
        Assert.Equal(7, version);
        var move = new Reschedule(version, Guid.NewGuid(), now.AddHours(64), true, true, true);
        await Expect(409, Call(path + "/reschedule", move with { AcceptCritical = false, Key = Guid.NewGuid() }, manager));
        Assert.Equal(approved, (await Get(path)).GetProperty("approved").GetGuid());
        await Post(path + "/reschedule", move);
        var shifted = await Route();
        Assert.Equal(digest, shifted.GetProperty("digest").GetString());
        Assert.Equal(1, weather.Routing);
        Assert.Equal(1, (await Get("plans/usage")).GetProperty("used").GetInt32());
        departure = shifted.GetProperty("option").GetProperty("departure").GetDateTimeOffset();
        time.Now = departure.AddMinutes(-29);
        await Cycle();
        var delivered = (await Ok(Call("inbox", bearer: driver))).EnumerateArray().First();
        Assert.Equal("Email", delivered.GetProperty("channel").GetString());
        Assert.True(delivered.GetProperty("accepted").GetDateTimeOffset() - delivered.GetProperty("due").GetDateTimeOffset()
            <= TimeSpan.FromMinutes(2));
        var read = "inbox/" + delivered.GetProperty("id").GetGuid() + "/read";
        await Expect(404, Call(read, new { }, foreign));
        await Expect(204, Call(read, new { }, driver));
        await Expect(204, Call(read, new { }, driver));
        time.Now = departure.AddMinutes(12);
        var pending = await db.Set<Work>().AsNoTracking().FirstAsync(w => w.PlanId == id && w.Segment == 2 && w.State == WorkState.Pending);
        await Expect(409, Call(trip + "/start", new StartTrip(8, true), driver));
        var frozen = await Route();
        var begin = new StartTrip(frozen.GetProperty("operation").GetProperty("version").GetInt64(), true);
        await Task.WhenAll(Ok(Call(trip + "/start", begin, driver)), Ok(Call(trip + "/start", begin, driver)));
        var underway = await Route();
        Assert.Equal(pending.Due.AddMinutes(12), (await db.Set<Work>().SingleAsync(w => w.Id == pending.Id)).Due);
        Assert.Equal(shifted.GetProperty("stops")[0].GetProperty("start").GetDateTimeOffset().AddMinutes(12),
            underway.GetProperty("stops")[0].GetProperty("start").GetDateTimeOffset());
        Assert.Equal(frozen.GetProperty("itinerary")[0].GetProperty("weather").GetRawText(),
            underway.GetProperty("itinerary")[0].GetProperty("weather").GetRawText());
        sink.PushResult = Acceptance.Accepted;
        time.Now = pending.Due.AddMinutes(12);
        await Cycle();
        Assert.Equal("Push", (await db.Set<Work>().AsNoTracking().SingleAsync(w => w.Id == pending.Id)).Channel);
        await Ok(Call(trip + "/finish", new { }, driver));
        await Ok(Call(trip + "/finish", new { }, driver));
        await Cycle();
        Assert.Equal(sink.Accepted.Count, sink.Accepted.Distinct().Count());
        Assert.Single((await Get("history")).EnumerateArray());
        Assert.Empty((await Ok(Call("history", bearer: foreign))).EnumerateArray());
        await Expect(200, Call("history?csv=true", bearer: manager));
        await Expect(403, Call("history", bearer: driver));
        Assert.Equal(1, weather.Routing);
        var later = draft with { Target = time.Now.AddDays(17), WithStops = false, Destination = new("C", 0, .03) };
        string delayed = "plans/" + (await Post("plans", later)).GetProperty("id").GetGuid();
        var before = await db.Set<MonthlyUsage>().CountAsync();
        await Expect(202, Call(delayed + "/analyze", new Calculation(1, Guid.NewGuid()), manager));
        Assert.Equal(before, await db.Set<MonthlyUsage>().CountAsync());
        time.Now = time.Now.AddDays(3).AddHours(1);
        await Cycle();
        Assert.Equal(before + 1, await db.Set<MonthlyUsage>().CountAsync());
        var delayedResult = await Get(delayed);
        Assert.Equal((int)PlanStatus.Analyzed, delayedResult.GetProperty("status").GetInt32());
        var delayedOptions = await Get(delayed + "/analyses/" + delayedResult.GetProperty("latest").GetGuid());
        var selected = delayedOptions.GetProperty("options")[0].GetProperty("id").GetGuid();
        await Post(delayed + "/approve", new Decision(2, selected, true, true, true));
        await Post(delayed + "/share", new ShareTrip(3, driverId));
        var replacement = new Invite("next@example.invalid", UserRole.Driver, Guid.Parse(delayed[6..]), selected, true);
        await Expect(400, Call("users/invite", replacement with { ConfirmReassignment = false }, manager));
        await Post("users/invite", replacement);
        var acceptTrip = new AcceptInvite(mail.Token(replacement.Email), "Fixture", password, true, true);
        await Expect(204, Call("accounts/accept", acceptTrip));
        await Expect(400, Call("accounts/accept", acceptTrip));
        await Expect(404, Call("trips/" + delayed[6..], bearer: driver));
        weather.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        time.Now = time.Now.AddHours(6).AddMinutes(1);
        var monitoring = Cycle();
        await weather.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Expect(204, Call(delayed + "/cancel?version=4", new { }, manager));
        weather.Pause.SetResult();
        await monitoring;
        Assert.Equal((int)PlanStatus.Cancelled, (await Get(delayed)).GetProperty("status").GetInt32());
        Assert.Single((await Get(delayed + "/analyses")).EnumerateArray());
        Assert.False(await db.Set<Work>().AnyAsync(w => w.PlanId == replacement.PlanId && w.State == WorkState.Pending));
        weather.Pause = null;
        weather.Storm = false;
        var latePlan = "plans/" + (await Post("plans", draft with
        { WithStops = false, Target = time.Now.AddMinutes(45) })).GetProperty("id").GetGuid();
        var lateResult = await Post(latePlan + "/analyze", new Calculation(1, Guid.NewGuid()));
        var lateOptions = await Get(latePlan + "/analyses/" + lateResult.GetProperty("analysisId").GetGuid());
        var lateChoice = lateOptions.GetProperty("options").EnumerateArray()
            .First(o => o.GetProperty("shift").GetString() == "00:00:00").GetProperty("id").GetGuid();
        await Post(latePlan + "/approve", new Decision(2, lateChoice, true, true));
        await Cycle();
        Assert.Equal(4, (await Get(latePlan)).GetProperty("version").GetInt32());
        time.Now = time.Now.AddMinutes(76);
        await Task.WhenAll(Cycle(), Cycle());
        await Cycle();
        Assert.Single((await Get("inbox")).EnumerateArray(), x => x.GetProperty("message").GetString() == "LateStart");
        await app.StopAsync();
    }
}
