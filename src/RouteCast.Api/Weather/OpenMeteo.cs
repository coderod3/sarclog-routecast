using System.Net;
using System.Text.Json;
using RouteCast.Api.Providers;

namespace RouteCast.Api.Weather;

public sealed class OpenMeteo(HttpClient http, TimeProvider clock, IApiQuota? quota = null) : IHourlyProvider
{
    public const string ProviderName = "Open-Meteo";
    public string Name => ProviderName;
    public int BatchSize => 50;
    private long blockedUntil;

    public async Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct) =>
        (await FetchManyAsync([point], ct, new()))[0];

    public async Task<ForecastWindow[]> FetchManyAsync(ForecastPoint[] points, CancellationToken ct, ForecastMeter meter)
    {
        ForecastWindow[] Fail(ForecastError error, DateTimeOffset? retry = null) =>
            points.Select(_ => ForecastWindow.Failed(error, retry)).ToArray();
        var now = clock.GetUtcNow();
        var until = new DateTimeOffset(Interlocked.Read(ref blockedUntil), TimeSpan.Zero);
        if (now < until) return Fail(ForecastError.RateLimited, until);
        if (quota != null && !await quota.ReserveAsync(ApiService.AlternateWeather, points.Length, ct)) return Fail(ForecastError.Budget);
        string Join(Func<ForecastPoint, decimal> axis) =>
            string.Join(',', points.Select(p => axis(p).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var uri = $"https://api.open-meteo.com/v1/forecast?latitude={Join(p => p.Latitude)}&longitude={Join(p => p.Longitude)}" +
            "&hourly=precipitation,wind_speed_10m,wind_gusts_10m,visibility,temperature_2m&forecast_days=16" +
            "&timezone=GMT&timeformat=unixtime&wind_speed_unit=kmh&precipitation_unit=mm&temperature_unit=celsius";
        try
        {
            using var response = await http.GetAsync(uri, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var next = response.Headers.RetryAfter?.Date ?? now + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
                Interlocked.Exchange(ref blockedUntil, next.UtcTicks);
                return Fail(ForecastError.RateLimited, next.ToUniversalTime());
            }
            if (!response.IsSuccessStatusCode) return Fail(ForecastError.Unavailable);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var rows = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToArray() : [doc.RootElement];
            return rows.Length == points.Length ? rows.Select(r => Parse(r, now)).ToArray() : Fail(ForecastError.InvalidPayload);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return Fail(ForecastError.Timeout); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return Fail(ForecastError.Transport); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException
            or FormatException or OverflowException)
        { return Fail(ForecastError.InvalidPayload); }
    }

    private static ForecastWindow Parse(JsonElement root, DateTimeOffset now)
    {
        if (root.GetProperty("utc_offset_seconds").GetInt32() != 0) return ForecastWindow.Failed(ForecastError.InvalidPayload);
        var rows = root.GetProperty("hourly");
        var times = rows.GetProperty("time").EnumerateArray().Select((t, i) => (At: t.GetInt64(), i)).ToDictionary(x => x.At, x => x.i);
        var hours = new Dictionary<DateTimeOffset, ForecastHour>();
        foreach (var at in times.Keys)
        {
            decimal? Read(string field, bool preceding = false)
            {
                if (!times.TryGetValue(at + (preceding ? 3600 : 0), out var i) || !rows.TryGetProperty(field, out var column) ||
                    column.GetArrayLength() <= i || column[i].ValueKind != JsonValueKind.Number || !column[i].TryGetDecimal(out var value))
                    return null;
                return value;
            }
            var hour = DateTimeOffset.FromUnixTimeSeconds(at);
            hours[hour] = new(hour, now, ProviderName, "UTC", Read("precipitation", true), Read("wind_speed_10m"),
                Read("wind_gusts_10m", true), Read("visibility"), Read("temperature_2m"));
        }
        return new(hours, hours.Count == 0 ? null : hours.Keys.Max().AddHours(1));
    }
}
