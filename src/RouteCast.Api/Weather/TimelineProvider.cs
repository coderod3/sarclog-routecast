using System.Globalization;
using System.Net;
using System.Text.Json;
using RouteCast.Api.Providers;

namespace RouteCast.Api.Weather;

public sealed class TimelineProvider(HttpClient http, string key, TimeProvider clock, int batchSize = 1,
    IApiQuota? quota = null) : IHourlyProvider
{
    public int BatchSize { get; } = Math.Clamp(batchSize, 1, 20);
    public string Name => "Visual Crossing";
    private readonly Lock state = new();
    private int requests;
    public int HttpCalls => Volatile.Read(ref requests);
    private ForecastError accessError;
    private DateTimeOffset blockedUntil, accessUntil, invalidUntil;

    public async Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken cancellationToken)
        => (await FetchManyAsync([point], cancellationToken, new ForecastMeter()))[0];

    public async Task<ForecastWindow[]> FetchManyAsync(ForecastPoint[] points, CancellationToken cancellationToken,
        ForecastMeter meter)
    {
        var windows = await SendAsync(points, cancellationToken, meter);
        if (quota == null || windows.FirstOrDefault() is not { Error: ForecastError.RateLimited, RetryAfterUtc: { } retry }) return windows;
        var delay = retry - clock.GetUtcNow();
        if (delay > TimeSpan.FromSeconds(5) || delay < TimeSpan.Zero) return windows;
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds) + 1), cancellationToken);
        return await SendAsync(points, cancellationToken, meter);
    }

    private async Task<ForecastWindow[]> SendAsync(ForecastPoint[] points, CancellationToken cancellationToken,
        ForecastMeter meter)
    {
        if (points.Any(point => point.Latitude is < -90 or > 90 || point.Longitude is < -180 or > 180 || point.SizeDegrees <= 0))
            throw new ArgumentOutOfRangeException(nameof(points));
        cancellationToken.ThrowIfCancellationRequested();
        ForecastWindow[] Fail(ForecastError error, DateTimeOffset? retry = null) =>
            Enumerable.Repeat(ForecastWindow.Failed(error, retry), points.Length).ToArray();
        void Until(ref DateTimeOffset field, DateTimeOffset value) { lock (state) if (value > field) field = value; }
        try
        {
            if (string.IsNullOrWhiteSpace(key)) return Fail(ForecastError.Unauthorized);
            lock (state)
            {
                var at = clock.GetUtcNow();
                if (points.Length > 1 && at < invalidUntil) return Fail(ForecastError.InvalidPayload);
                if (at < accessUntil) return Fail(accessError);
                if (at < blockedUntil) return Fail(ForecastError.RateLimited, blockedUntil);
            }

            var locations = points.Select(p => FormattableString.Invariant($"{p.Latitude},{p.Longitude}"));
            var path = points.Length == 1 ? "timeline/" + locations.Single() + "?" :
                "timelinemulti?locations=" + Uri.EscapeDataString(string.Join("|", locations)) + "&";
            string uri = "https://weather.visualcrossing.com/VisualCrossingWebServices/rest/services/" +
                path + "unitGroup=metric&include=hours&contentType=json" +
                "&elements=datetime,datetimeEpoch,temp,precip,windspeed,windgust,visibility,source&key=" +
                Uri.EscapeDataString(key);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var reservedAt = clock.GetUtcNow();
            if (quota != null && !await quota.ReserveAsync(ApiService.Weather, points.Length, cancellationToken))
                return Fail(ForecastError.Budget);
            foreach (var point in points) meter.Sent.TryAdd(point, 0);
            meter.RecordHttp();
            Interlocked.Increment(ref requests);
            using var response = await http.SendAsync(request, deadline.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var now = clock.GetUtcNow();
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? TimeSpan.FromMinutes(1);
                var next = retry?.Date ?? (delay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay);
                if (next <= now) next = now.AddSeconds(1);
                Until(ref blockedUntil, next.ToUniversalTime());
                return Fail(ForecastError.RateLimited, next.ToUniversalTime());
            }
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                var denied = response.StatusCode == HttpStatusCode.Unauthorized
                    ? ForecastError.Unauthorized : ForecastError.Forbidden;
                lock (state) { accessUntil = clock.GetUtcNow().AddMinutes(1); accessError = denied; }
                return Fail(denied);
            }
            if (points.Length > 1 && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
                Until(ref invalidUntil, clock.GetUtcNow().AddMinutes(1));
            if (!response.IsSuccessStatusCode)
                return Fail(response.StatusCode == HttpStatusCode.RequestTimeout
                    ? ForecastError.Timeout : ForecastError.Unavailable);

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token),
                cancellationToken: deadline.Token);
            var root = json.RootElement;
            var nowUtc = clock.GetUtcNow();
            if (points.Length == 1)
            {
                if (BatchSize > 1 && (!root.TryGetProperty("latitude", out _) || !root.TryGetProperty("longitude", out _)))
                    return Fail(ForecastError.InvalidPayload);
                if (root.TryGetProperty("latitude", out var latitude) && latitude.GetDecimal() != points[0].Latitude ||
                    root.TryGetProperty("longitude", out var longitude) && longitude.GetDecimal() != points[0].Longitude)
                    return Fail(ForecastError.InvalidPayload);
                var single = Parse(root, nowUtc);
                if (single.QueryCost is int value)
                {
                    if (quota != null) await quota.ConfirmAsync(ApiService.Weather, reservedAt, 1, value, cancellationToken);
                }
                return [single];
            }
            var windows = Fail(ForecastError.InvalidPayload);
            var seen = new HashSet<int>();
            foreach (var item in root.GetProperty("locations").EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("latitude", out var lat) || lat.ValueKind != JsonValueKind.Number ||
                    !lat.TryGetDecimal(out var y) || !item.TryGetProperty("longitude", out var lon) ||
                    lon.ValueKind != JsonValueKind.Number || !lon.TryGetDecimal(out var x)) continue;
                int i = Array.FindIndex(points, p => p.Latitude == y && p.Longitude == x);
                if (i < 0) continue;
                if (!seen.Add(i)) { windows[i] = ForecastWindow.Failed(ForecastError.InvalidPayload); continue; }
                try { windows[i] = Parse(item, nowUtc); }
                catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException
                    or InvalidOperationException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
                { windows[i] = ForecastWindow.Failed(ForecastError.InvalidPayload); }
            }
            if (root.TryGetProperty("queryCost", out var total) && total.ValueKind == JsonValueKind.Number &&
                total.TryGetInt32(out var n) && n >= 0)
            {
                for (int i = 0; i < windows.Length; i++)
                    windows[i] = windows[i] with { QueryCost = i == 0 ? n : null };
            }
            var actual = (int)Math.Min(int.MaxValue, windows.Sum(w => (long)(w.QueryCost ?? 0)));
            bool hasTotal = total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var rootCost) && rootCost >= 0;
            if (quota != null && (hasTotal || windows.All(w => w.QueryCost != null)))
                await quota.ConfirmAsync(ApiService.Weather, reservedAt, points.Length, actual, cancellationToken);
            if (windows.All(w => w.Error == ForecastError.InvalidPayload)) Until(ref invalidUntil, nowUtc.AddMinutes(1));
            return windows;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            return Fail(ForecastError.Timeout);
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return Fail(ForecastError.Transport);
        }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException
            or InvalidOperationException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            if (points.Length > 1) Until(ref invalidUntil, clock.GetUtcNow().AddMinutes(1));
            return Fail(ForecastError.InvalidPayload);
        }
    }

    private ForecastWindow Parse(JsonElement root, DateTimeOffset obtained)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(root.GetProperty("timezone").GetString()!);
        var today = TimeZoneInfo.ConvertTime(obtained, zone).Date;
        var hours = new Dictionary<DateTimeOffset, ForecastHour>();
        var seen = new HashSet<DateTimeOffset>();
        bool invalid = false;
        foreach (var day in root.GetProperty("days").EnumerateArray())
        {
            if (day.ValueKind != JsonValueKind.Object || !day.TryGetProperty("datetime", out var dateField) ||
                !DateTime.TryParseExact(dateField.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) || !day.TryGetProperty("hours", out var rows) ||
                rows.ValueKind != JsonValueKind.Array) { invalid = true; continue; }
            if (date < today || date >= today.AddDays(15)) continue;
            foreach (var item in rows.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("datetimeEpoch", out var field) ||
                    field.ValueKind != JsonValueKind.Number || !field.TryGetInt64(out var epoch) ||
                    epoch is < -62135596800 or > 253402300799) { invalid = true; continue; }
                var instant = DateTimeOffset.FromUnixTimeSeconds(epoch);
                var local = TimeZoneInfo.ConvertTime(instant, zone);
                if (instant.Ticks % TimeSpan.TicksPerHour != 0 || local.Date != date ||
                    !item.TryGetProperty("datetime", out var time) || local.ToString("HH:mm:ss", CultureInfo.InvariantCulture) != time.ToString())
                { invalid = true; continue; }
                if (!item.TryGetProperty("source", out var source) || source.ToString() != "fcst") continue;
                if (!seen.Add(instant)) { invalid = true; hours.Remove(instant); continue; }
                var visibility = Number(item, "visibility");
                var temp = Number(item, "temp");
                hours.Add(instant, new(instant, obtained, Name, zone.Id, Number(item, "precip"),
                    Number(item, "windspeed"), Number(item, "windgust"),
                    visibility <= decimal.MaxValue / 1000 ? visibility * 1000 : null, temp));
            }
        }
        if (invalid && hours.Count == 0) throw new JsonException();
        var horizon = TimeZoneInfo.ConvertTimeToUtc(today.AddDays(15), zone);
        return new(hours, new DateTimeOffset(horizon))
        {
            QueryCost = root.TryGetProperty("queryCost", out var cost) && cost.ValueKind == JsonValueKind.Number && cost.TryGetInt32(out var n) && n >= 0 ? n : null
        };
    }

    private static decimal? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDecimal(out var number) && number >= (name == "temp" ? -273.15m : 0m) ? number : null;
}
