using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;

namespace RouteCast.Api.Planning;

public record OperationSettings(TimeSpan Interval, TimeSpan Lead, TimeSpan Tolerance)
{
    public static OperationSettings Read(IConfiguration config)
    {
        var interval = config.GetValue("Registry:MonitorHours", 6);
        var lead = config.GetValue("Registry:LeadMinutes", 30);
        var tolerance = config.GetValue("Registry:ToleranceMinutes", 30);
        if (interval is < 1 or > 168 || lead is < 0 or > 1440 || tolerance is < 0 or > 1440)
            throw new InvalidOperationException("Invalid operation settings.");
        return new(TimeSpan.FromHours(interval), TimeSpan.FromMinutes(lead), TimeSpan.FromMinutes(tolerance));
    }
}

public static class Scheduler
{
    private const string Deliveries = "delivery", Analyses = "monitor";

    public static bool AddScheduler(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue("Registry:Scheduler", false)) return false;
        var connection = builder.Configuration.GetConnectionString("DefaultConnection");
        builder.Services.AddHangfire(cfg => cfg.UseSimpleAssemblyNameTypeSerializer().UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(options => options.UseNpgsqlConnection(connection),
                new PostgreSqlStorageOptions { QueuePollInterval = TimeSpan.FromSeconds(2) }));
        void Server(string queue, int workers) => builder.Services.AddHangfireServer(o =>
        {
            o.ServerName = $"{Environment.MachineName}:{Environment.ProcessId}:{queue}";
            o.Queues = [queue];
            o.WorkerCount = workers;
            o.SchedulePollingInterval = TimeSpan.FromSeconds(5);
        });
        Server(Deliveries, 2);
        Server(Analyses, 2);
        return true;
    }

    public static void RegisterJobs(this WebApplication app)
    {
        var jobs = app.Services.GetRequiredService<IRecurringJobManager>();
        jobs.RemoveIfExists("routecast-dispatch");
        jobs.AddOrUpdate<Dispatcher>("routecast-delivery", Deliveries, x => x.Tick(WorkLane.Delivery, CancellationToken.None), Cron.Minutely);
        jobs.AddOrUpdate<Dispatcher>("routecast-monitor", Analyses, x => x.Tick(WorkLane.Analysis, CancellationToken.None), Cron.Minutely);
        jobs.AddOrUpdate<Connections.ConnectionReview>("routecast-connections", Analyses, x => x.Run(CancellationToken.None), Cron.Hourly);
        jobs.AddOrUpdate<Maintenance>("routecast-maintenance", Analyses, x => x.Run(CancellationToken.None), Cron.Daily(6));
    }
}

public sealed class Maintenance(RouteCastDbContext db, TimeProvider clock)
{
    public async Task Run(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var old = now.AddDays(-2);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Forecasts" f WHERE f."RetrievedUtc" < {old}
              AND NOT EXISTS (SELECT 1 FROM "ForecastEvidence" e WHERE e."ForecastId" = f."Id")
              AND NOT EXISTS (SELECT 1 FROM "ForecastEvidence" e WHERE e."AlternateId" = f."Id")
            """, ct);
        await db.Set<Pavement.RoadSurface>().Where(x => x.ExpiresUtc < now).ExecuteDeleteAsync(ct);
        var day = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-90);
        await db.Set<Providers.ApiUsage>().Where(x => x.Day < day).ExecuteDeleteAsync(ct);
    }
}

public enum WorkLane { Delivery, Analysis }

public sealed class Dispatcher(IServiceScopeFactory scopes, TimeProvider clock)
{
    [AutomaticRetry(Attempts = 0)]
    public Task Tick(WorkLane lane, CancellationToken ct) => Run(lane == WorkLane.Delivery
        ? [(int)WorkKind.Delivery, (int)WorkKind.Late] : [(int)WorkKind.Monitor, (int)WorkKind.Forecast], null, ct);

    internal Task Deliver(Guid id, CancellationToken ct) => Run([(int)WorkKind.Delivery], id, ct);

    private async Task Run(int[] kinds, Guid? only, CancellationToken ct)
    {
        for (int i = 0; i < 100; i++)
        {
            ct.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
            var now = clock.GetUtcNow();
            Work? item;
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                item = await db.Set<Work>().FromSqlInterpolated($"""
                    SELECT * FROM "Work" WHERE "State" IN (0,1) AND "Ready" <= {now} AND "Kind" = ANY({kinds})
                      AND ({only}::uuid IS NULL OR "Id" = {only})
                    ORDER BY "Ready", "Kind", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
                    """).FirstOrDefaultAsync(ct);
                if (item == null) return;
                if (item.State == WorkState.Running && item.Kind == WorkKind.Delivery && item.Attempted != null)
                {
                    item.State = WorkState.Uncertain;
                    item.Error = "AcceptanceUnknown";
                }
                else if (item.Attempt >= 4)
                {
                    item.State = WorkState.Failed;
                    item.Error = "LeaseExpired";
                }
                else
                {
                    item.State = WorkState.Running;
                    item.Lease = Guid.NewGuid();
                    item.Attempt++;
                    item.Ready = now.AddMinutes(3);
                }
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            if (item.State != WorkState.Running) continue;
            db.ChangeTracker.Clear();
            try
            {
                await scope.ServiceProvider.GetRequiredService<Planner>().ExecuteWork(item, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                db.ChangeTracker.Clear();
                await using var recovery = await db.Database.BeginTransactionAsync(ct);
                var failed = await db.Set<Work>().FromSqlInterpolated($"""
                    SELECT * FROM "Work" WHERE "CompanyId" = {item.CompanyId} AND "Id" = {item.Id}
                      AND "State" = 1 AND "Lease" = {item.Lease} FOR UPDATE
                    """).SingleOrDefaultAsync(ct);
                if (failed == null) continue;
                if (failed.Kind == WorkKind.Delivery && failed.Attempted.HasValue)
                {
                    failed.State = WorkState.Uncertain;
                    failed.Error = "AcceptanceUnknown";
                }
                else Retry(failed, clock.GetUtcNow(), "ExecutionFailure");
                await db.SaveChangesAsync(ct);
                await recovery.CommitAsync(ct);
            }
        }
    }

    internal static void Retry(Work item, DateTimeOffset now, string reason)
    {
        item.Error = reason;
        item.State = item.Attempt < 4 ? WorkState.Pending : WorkState.Failed;
        item.Ready = now.AddMinutes(1 << (item.Attempt - 1));
    }
}
