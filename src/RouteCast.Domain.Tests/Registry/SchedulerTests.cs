using Hangfire;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using RouteCast.Api.Accounts;
using RouteCast.Api.Cargo;
using RouteCast.Api.Data;
using RouteCast.Api.Data.Config;
using RouteCast.Api.Fleet;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Notifications;
using RouteCast.Api.Planning;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Registry;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public partial class RegistryTests
{
    [PostgresFact]
    public async Task HangfireRestart()
    {
        var socket = Environment.GetEnvironmentVariable("ROUTECAST_TEST_SOCKET")!;
        Assert.Matches(@"^/tmp/routecast-test-[A-Za-z0-9]{8}$", socket);
        var cs = new NpgsqlConnectionStringBuilder
        {
            Host = socket,
            Database = "routecast_test",
            Username = Environment.UserName,
            SearchPath = "scheduler_test,public",
            Pooling = false
        };
        var sink = new Transport();
        WebApplication Host()
        {
            var builder = TestHost(cs.ConnectionString);
            builder.Services.AddSingleton<INotificationTransport>(sink);
            Assert.False(builder.AddScheduler());
            builder.Configuration["Registry:Scheduler"] = "true";
            Assert.True(builder.AddScheduler());
            return builder.Build();
        }
        await using var db = new RouteCastDbContext(new DbContextOptionsBuilder<RouteCastDbContext>()
            .UseRouteCast(cs.ConnectionString).Options);
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA scheduler_test");
        await db.Database.MigrateAsync();
        var co = new Company { Name = "Fixture", Document = "fixture" };
        var user = new User { Id = Guid.NewGuid(), Role = UserRole.Manager, Email = "scheduler@example.invalid" };
        db.Add(new Membership { User = user, Company = co, Confirmed = true, PrivacyVersion = "test", TermsVersion = "test" });
        var vehicle = new Vehicle { CompanyId = co.Id, Type = new() { CompanyId = co.Id } };
        var cargo = new CargoType { CompanyId = co.Id, Profile = Registration.Defaults(CargoCategory.General) };
        db.Add(vehicle);
        db.Add(cargo);
        var plan = new PlannedRoute
        {
            CompanyId = co.Id,
            DriverId = user.Id,
            VehicleId = vehicle.Id,
            CargoId = cargo.Id,
            Status = PlanStatus.Completed,
            Draft = """{"Origin":{"Label":"A","Latitude":0,"Longitude":0},"Destination":{"Label":"B","Latitude":0,"Longitude":0},"HighVehicle":false,"WithStops":true}""",
            Target = DateTimeOffset.UtcNow
        };
        db.Add(plan);
        await db.SaveChangesAsync();
        var due = DateTimeOffset.UtcNow;
        Work Item(string key) => new()
        {
            Key = key,
            Kind = WorkKind.Delivery,
            PlanId = plan.Id,
            CompanyId = co.Id,
            Recipient = user.Id,
            Message = "Completed",
            Due = due,
            Ready = due
        };
        var job = Item("restart");
        var uncertain = Item("unknown");
        uncertain.State = WorkState.Running;
        uncertain.Attempted = due;
        uncertain.Lease = Guid.NewGuid();
        await using (var first = Host())
        {
            first.RegisterJobs();
            await first.StartAsync();
            await first.StopAsync();
            db.AddRange(job, uncertain);
            await db.SaveChangesAsync();
        }
        await using var second = Host();
        second.RegisterJobs();
        await second.StartAsync();
        var recurring = second.Services.GetRequiredService<IRecurringJobManager>();
        recurring.Trigger("routecast-delivery");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!await db.Set<Work>().AnyAsync(w => w.Id == job.Id && w.State == WorkState.Done, limit.Token))
            await Task.Delay(200, limit.Token);
        await db.Entry(job).ReloadAsync();
        while (!await db.Set<Work>().AnyAsync(w => w.Id == uncertain.Id && w.State == WorkState.Uncertain, limit.Token))
            await Task.Delay(100, limit.Token);
        await db.Entry(uncertain).ReloadAsync();
        Assert.Equal(WorkState.Uncertain, uncertain.State);
        Assert.Single(sink.Accepted);
        Assert.NotNull(job.Accepted);
        Assert.True(job.Accepted - job.Due <= TimeSpan.FromMinutes(2));
        log.WriteLine($"Hangfire local attempt_ms={(job.Attempted - job.Due)?.TotalMilliseconds:F0} accepted_ms={(job.Accepted - job.Due)?.TotalMilliseconds:F0}");
        var failed = Item("retry");
        failed.Ready = DateTimeOffset.UtcNow;
        db.Add(failed);
        await db.SaveChangesAsync();
        sink.EmailResult = Acceptance.Unavailable;
        var dispatcher = second.Services.GetRequiredService<Dispatcher>();
        await dispatcher.Tick(WorkLane.Delivery, default);
        await db.Entry(failed).ReloadAsync();
        Assert.Equal(WorkState.Pending, failed.State);
        Assert.Null(failed.Accepted);
        Assert.True(failed.Ready > failed.Attempted);
        failed.Ready = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        sink.EmailResult = Acceptance.Accepted;
        await dispatcher.Tick(WorkLane.Delivery, default);
        await db.Entry(failed).ReloadAsync();
        Assert.Equal(WorkState.Done, failed.State);
        Assert.Equal(2, failed.Attempt);
        await second.StopAsync();
    }
}
