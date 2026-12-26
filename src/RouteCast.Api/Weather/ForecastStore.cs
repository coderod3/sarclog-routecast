using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;

namespace RouteCast.Api.Weather;

public class ForecastRecord
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = "";
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public decimal SizeDegrees { get; set; }
    public DateTimeOffset RetrievedUtc { get; set; }
    public DateTimeOffset? HorizonUtc { get; set; }
    public string TimeZone { get; set; } = "";
    public string Hours { get; set; } = "";

    internal static void Configure(ModelBuilder model)
    {
        var row = model.Entity<ForecastRecord>();
        row.ToTable("Forecasts");
        row.Property(x => x.Hours).HasColumnType("jsonb");
        row.HasIndex(x => new { x.Latitude, x.Longitude, x.Provider, x.RetrievedUtc });
        row.HasIndex(x => x.RetrievedUtc);
    }

    private sealed record Series(long First, decimal?[]?[] Values);

    internal static ForecastRecord From(string provider, ForecastPoint point, ForecastWindow window, DateTimeOffset at)
    {
        var first = window.Hours.Count == 0 ? DateTimeOffset.UnixEpoch : window.Hours.Keys.Min();
        var count = window.Hours.Count == 0 ? 0 : (int)(window.Hours.Keys.Max() - first).TotalHours + 1;
        var values = new decimal?[]?[count];
        foreach (var (time, h) in window.Hours)
            values[(int)(time - first).TotalHours] = [h.PrecipitationMmPerHour, h.WindKph, h.GustKph, h.VisibilityMeters, h.TemperatureCelsius];
        return new()
        {
            Id = Guid.CreateVersion7(),
            Provider = provider,
            Latitude = point.Latitude,
            Longitude = point.Longitude,
            SizeDegrees = point.SizeDegrees,
            RetrievedUtc = at,
            HorizonUtc = window.HorizonExclusiveUtc,
            TimeZone = window.Hours.Values.FirstOrDefault()?.TimeZone ?? "UTC",
            Hours = JsonSerializer.Serialize(new Series(first.ToUnixTimeSeconds(), values))
        };
    }

    internal ForecastWindow ToWindow()
    {
        var series = JsonSerializer.Deserialize<Series>(Hours)!;
        var hours = new Dictionary<DateTimeOffset, ForecastHour>(series.Values.Length);
        for (int i = 0; i < series.Values.Length; i++)
            if (series.Values[i] is { } v)
            {
                var at = DateTimeOffset.FromUnixTimeSeconds(series.First + i * 3600L);
                hours[at] = new(at, RetrievedUtc, Provider, TimeZone, v[0], v[1], v[2], v[3], v[4]) { RecordId = Id };
            }
        return new(hours, HorizonUtc);
    }
}

public interface IForecastStore
{
    Task<IReadOnlyList<(ForecastPoint Point, ForecastWindow Window, DateTimeOffset At)>> LoadAsync(string provider,
        IReadOnlyCollection<ForecastPoint> points, DateTimeOffset after, CancellationToken ct);

    Task<ForecastWindow[]> SaveAsync(string provider,
        IReadOnlyList<(ForecastPoint Point, ForecastWindow Window, DateTimeOffset At)> answers, CancellationToken ct);
}

public sealed class ForecastStore(IServiceScopeFactory scopes) : IForecastStore
{
    public async Task<IReadOnlyList<(ForecastPoint, ForecastWindow, DateTimeOffset)>> LoadAsync(string provider,
        IReadOnlyCollection<ForecastPoint> points, DateTimeOffset after, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var latitudes = points.Select(p => p.Latitude).ToArray();
        var longitudes = points.Select(p => p.Longitude).ToArray();
        var rows = await db.Set<ForecastRecord>().FromSqlInterpolated($"""
            SELECT f.* FROM unnest({latitudes}, {longitudes}) AS p(latitude, longitude)
            CROSS JOIN LATERAL (SELECT * FROM "Forecasts" w WHERE w."Latitude" = p.latitude
                AND w."Longitude" = p.longitude AND w."Provider" = {provider} AND w."RetrievedUtc" > {after.ToUniversalTime()}
                ORDER BY w."RetrievedUtc" DESC LIMIT 1) f
            """).AsNoTracking().ToListAsync(ct);
        return rows.Select(r => (new ForecastPoint(r.Latitude, r.Longitude, r.SizeDegrees), r.ToWindow(), r.RetrievedUtc)).ToArray();
    }

    public async Task<ForecastWindow[]> SaveAsync(string provider,
        IReadOnlyList<(ForecastPoint Point, ForecastWindow Window, DateTimeOffset At)> answers, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var records = answers.Select(a => ForecastRecord.From(provider, a.Point, a.Window, a.At.ToUniversalTime())).ToArray();
        db.AddRange(records.AsEnumerable());
        await db.SaveChangesAsync(ct);
        return records.Select((r, i) => answers[i].Window with
        {
            Hours = answers[i].Window.Hours.ToDictionary(h => h.Key, h => h.Value with { RecordId = r.Id })
        }).ToArray();
    }
}
