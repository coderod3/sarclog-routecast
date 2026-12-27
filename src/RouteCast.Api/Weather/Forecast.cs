using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Weather;

public readonly record struct ForecastPoint(decimal Latitude, decimal Longitude, decimal SizeDegrees);
public readonly record struct ForecastKey(ForecastPoint Point, DateTimeOffset HourUtc);
public enum ForecastStatus { Fresh, Stale, Missing, BeyondHorizon, Failure }
public enum ForecastError { None, Budget, Unauthorized, Forbidden, RateLimited, Timeout, Transport, InvalidPayload, Unavailable }

public sealed record ForecastHour(DateTimeOffset ValidUtc, DateTimeOffset RetrievedUtc, string Provider,
    string TimeZone, decimal? PrecipitationMmPerHour, decimal? WindKph, decimal? GustKph,
    decimal? VisibilityMeters, decimal? TemperatureCelsius)
{
    [JsonIgnore] public Guid? RecordId { get; init; }
    [JsonIgnore] public Guid? AlternateId { get; init; }
    public Dictionary<string, DateTimeOffset>? FieldRetrievedUtc { get; init; }
    public Dictionary<string, string>? FieldSources { get; init; }
    public OfficialWeatherWarning? OfficialWarning { get; init; }
    public bool HasWeather => PrecipitationMmPerHour.HasValue || WindKph.HasValue || GustKph.HasValue ||
        VisibilityMeters.HasValue || TemperatureCelsius.HasValue;
    public bool EssentialComplete => PrecipitationMmPerHour.HasValue && WindKph.HasValue && VisibilityMeters.HasValue &&
        GustKph.HasValue && TemperatureCelsius.HasValue;
    public bool IsComplete => EssentialComplete && OfficialWarning.HasValue;

    public static ForecastHour Merge(ForecastHour? main, ForecastHour alternate)
    {
        var sources = new Dictionary<string, string>();
        var times = new Dictionary<string, DateTimeOffset>();
        decimal? Pick(string name, decimal? first, decimal? second)
        {
            var origin = first.HasValue ? main : second.HasValue ? alternate : null;
            if (origin == null) return null;
            sources[name] = origin.Provider;
            times[name] = origin.RetrievedUtc;
            return first ?? second;
        }
        var merged = alternate with
        {
            RetrievedUtc = main != null && main.RetrievedUtc < alternate.RetrievedUtc ? main.RetrievedUtc : alternate.RetrievedUtc,
            PrecipitationMmPerHour = Pick("rain", main?.PrecipitationMmPerHour, alternate.PrecipitationMmPerHour),
            WindKph = Pick("wind", main?.WindKph, alternate.WindKph),
            GustKph = Pick("gust", main?.GustKph, alternate.GustKph),
            VisibilityMeters = Pick("visibility", main?.VisibilityMeters, alternate.VisibilityMeters),
            TemperatureCelsius = Pick("temperature", main?.TemperatureCelsius, alternate.TemperatureCelsius),
            RecordId = main?.RecordId,
            AlternateId = alternate.RecordId
        };
        return !sources.ContainsValue(alternate.Provider) && main != null ? main : merged with
        {
            Provider = string.Join(" + ", sources.Values.Distinct().Order()),
            FieldSources = sources,
            FieldRetrievedUtc = times
        };
    }
}

public sealed record InmetNoticeSummary(string Id, OfficialWeatherWarning Color, DateTimeOffset From, DateTimeOffset Until)
{
    public string? Source { get; init; }
}

public sealed record ForecastResult(ForecastStatus Status, ForecastHour? Hour = null,
    ForecastError Error = ForecastError.None, DateTimeOffset? RetryAfterUtc = null)
{
    public DateTimeOffset? InmetUtc { get; init; }
    public string? AlternateIssue { get; init; }
    public bool InmetComplete { get; init; }
    public InmetNoticeSummary? Notice { get; init; }
    public bool EssentialComplete => Status == ForecastStatus.Fresh && Hour?.EssentialComplete == true;
    internal WeatherConditions Conditions() => new(Hour?.PrecipitationMmPerHour, Hour?.WindKph, Hour?.VisibilityMeters,
        Hour?.TemperatureCelsius, Hour?.GustKph, Notice?.Color ?? Hour?.OfficialWarning);
    public bool IsComplete => Status == ForecastStatus.Fresh && Hour?.IsComplete == true;
}

public sealed record ForecastWindow(IReadOnlyDictionary<DateTimeOffset, ForecastHour> Hours,
    DateTimeOffset? HorizonExclusiveUtc = null, ForecastError Error = ForecastError.None,
    DateTimeOffset? RetryAfterUtc = null)
{
    public int? QueryCost { get; init; }
    public static ForecastWindow Failed(ForecastError error, DateTimeOffset? retry = null) =>
        new(new Dictionary<DateTimeOffset, ForecastHour>(), null, error, retry);
}

public sealed class ForecastMeter
{
    internal readonly ConcurrentDictionary<ForecastPoint, byte> Sent = new();
    internal int Hits, Misses, Calls, Http, KnownCosts;
    internal long Cost;
    public void RecordHttp() => Interlocked.Increment(ref Http);
}

public interface IHourlyProvider
{
    string Name { get; }
    int BatchSize => 1;
    async Task<ForecastWindow[]> FetchManyAsync(ForecastPoint[] points, CancellationToken ct, ForecastMeter meter)
    {
        var windows = new ForecastWindow[points.Length];
        for (int i = 0; i < points.Length; i++) windows[i] = await FetchAsync(points[i], ct);
        return windows;
    }
    Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken cancellationToken);
}
