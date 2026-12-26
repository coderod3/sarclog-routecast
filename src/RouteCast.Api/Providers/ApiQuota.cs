using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;

namespace RouteCast.Api.Providers;

public enum ApiService { Search, Routing, MapAttributes, Surface, Weather, AlternateWeather, Summary }

public sealed record QuotaLimit(int Requests, int Records);
public sealed record QuotaUsage(int Requests, int Records, int Measured);

public interface IApiQuota
{
    DateTimeOffset ResetUtc { get; }
    QuotaLimit Limit(ApiService service);
    Task<QuotaUsage> ReadAsync(ApiService service, CancellationToken ct);
    Task<bool> ReserveAsync(ApiService service, int records, CancellationToken ct);
    Task ConfirmAsync(ApiService service, DateTimeOffset reservedAt, int reserved, int actual, CancellationToken ct);
}

public class ApiUsage
{
    public ApiService Service { get; set; }
    public DateOnly Day { get; set; }
    public int Requests { get; set; }
    public int Records { get; set; }
    public int Measured { get; set; }
}

public sealed class ApiQuota(IServiceScopeFactory scopes, IConfiguration config, TimeProvider clock,
    ILogger<ApiQuota> log) : IApiQuota
{
    private readonly Dictionary<ApiService, QuotaLimit> limits = Enum.GetValues<ApiService>()
        .ToDictionary(s => s, s => Configured(config.GetSection("Quota"), s));

    private static QuotaLimit Configured(IConfiguration section, ApiService service)
    {
        var (requests, records) = service switch
        {
            ApiService.Search => (2000, 2000),
            ApiService.Routing => (500, 500),
            ApiService.MapAttributes => (100, 100),
            ApiService.Surface => (2000, 2000),
            ApiService.Weather => (9000, 9000),
            ApiService.AlternateWeather => (8000, 8000),
            _ => (500, 500)
        };
        return new(Math.Max(0, section.GetValue($"{service}:Requests", requests)),
            Math.Max(0, section.GetValue($"{service}:Records", records)));
    }

    private static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(at.UtcDateTime);
    public DateTimeOffset ResetUtc => new(clock.GetUtcNow().UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
    public QuotaLimit Limit(ApiService service) => limits[service];

    public async Task<QuotaUsage> ReadAsync(ApiService service, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var day = Day(clock.GetUtcNow());
        var row = await db.Set<ApiUsage>().AsNoTracking().SingleOrDefaultAsync(x => x.Service == service && x.Day == day, ct);
        return new(row?.Requests ?? 0, row?.Records ?? 0, row?.Measured ?? 0);
    }

    public async Task<bool> ReserveAsync(ApiService service, int records, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(records);
        var limit = limits[service];
        if (limit.Requests < 1 || records > limit.Records) return false;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "ApiUsage" ("Service", "Day", "Requests", "Records", "Measured")
                VALUES ({(int)service}, {Day(clock.GetUtcNow())}, 1, {records}, 0)
                ON CONFLICT ("Service", "Day") DO UPDATE
                SET "Requests" = "ApiUsage"."Requests" + 1, "Records" = "ApiUsage"."Records" + {records}
                WHERE "ApiUsage"."Requests" < {limit.Requests} AND "ApiUsage"."Records" + {records} <= {limit.Records}
                """, ct) == 1;
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            log.LogError("API quota unavailable for {Service} ({Error}).", service, e.GetType().Name);
            return false;
        }
    }

    public async Task ConfirmAsync(ApiService service, DateTimeOffset reservedAt, int reserved, int actual, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(actual);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "ApiUsage" SET "Records" = GREATEST(0, "Records" + {actual - reserved}), "Measured" = "Measured" + {actual}
                WHERE "Service" = {(int)service} AND "Day" = {Day(reservedAt)}
                """, ct);
        }
        catch (Npgsql.NpgsqlException e)
        {
            log.LogWarning("API cost not recorded for {Service} ({Error}).", service, e.GetType().Name);
        }
    }
}

internal sealed class QuotaHandler(IApiQuota quota, ApiService service) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        await quota.ReserveAsync(service, 1, ct) ? await base.SendAsync(request, ct)
            : new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
            { RequestMessage = request, ReasonPhrase = "LocalQuota" };
}
