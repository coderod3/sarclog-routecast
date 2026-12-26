using System.Text.Json.Serialization;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Weather;

namespace RouteCast.Api.Analysis;

public sealed record AnalysisLimits(int MaxForecastCalls = int.MaxValue, int TimeoutSeconds = 14, int MaxVertices = 120_000);

public sealed record SegmentReport(double Meters, TimeSpan Driving, RoadClassification Road,
    RiskLevel? ObservedLevel, TimeSpan Weather, TimeSpan FreshEssential, TimeSpan Alerts,
    ForecastResult[] Forecasts, DistanceSource Distance, TimingSource Timing, bool Approximate,
    RiskLevel? MeteorologicalPeak, WeatherSample[] Samples)
{
    [JsonIgnore] public SegmentRiskResult?[] Factors { get; init; } = [];
    public bool MissingTemperature { get; init; }
    public bool MissingGust => Forecasts.Any(f => f.Hour is { GustKph: null });
    public string[] Missing => Forecasts.Select(f => f.Hour).OfType<ForecastHour>().SelectMany(h => new[]
    {
        h.PrecipitationMmPerHour == null ? "chuva" : null, h.WindKph == null ? "vento médio" : null,
        h.GustKph == null ? "rajadas" : null, h.VisibilityMeters == null ? "visibilidade" : null,
        MissingTemperature && h.TemperatureCelsius == null ? "temperatura" : null
    }).OfType<string>().Distinct().ToArray();
    public int PeakIndex => Array.FindIndex(Factors, f => f?.OverallLevel != null && f.OverallLevel == ObservedLevel);
}

public sealed record CandidateReport(DateTimeOffset Departure, DateTimeOffset Arrival, TimeSpan Shift,
    bool Feasible, JourneyEvent[] Stops, ObservedRisk Risk, bool Comparable, bool Confirmed,
    SegmentReport[] Segments, bool BeyondHorizon)
{
    public Dictionary<string, long> FreshTicks
    {
        get
        {
            var rows = Segments.SelectMany(s => s.Samples.Zip(s.Forecasts))
                .Where(x => x.Second is { Status: ForecastStatus.Fresh, Hour: not null })
                .Select(x => (x.First.DrivingDuration.Ticks, Hour: x.Second.Hour!)).ToArray();
            long Total(Func<ForecastHour, decimal?> value) => rows.Where(r => value(r.Hour).HasValue).Sum(r => r.Ticks);
            return new()
            {
                ["rain"] = Total(h => h.PrecipitationMmPerHour),
                ["wind"] = Total(h => h.WindKph),
                ["gust"] = Total(h => h.GustKph),
                ["visibility"] = Total(h => h.VisibilityMeters),
                ["temperature"] = Total(h => h.TemperatureCelsius)
            };
        }
    }
    // Regra provisória: programar exige clima completo e o tipo de via predominante conhecido em cada trecho.
    public bool ApprovalEvidence => Comparable && RoadComplete && Segments.All(s => s.Forecasts.All(f => f.EssentialComplete));
    public bool WeatherComplete => Segments.All(s => s.FreshEssential == s.Driving);
    [JsonIgnore] public bool RoadComplete => Segments.All(s => s.Road.Type.HasValue);
    [JsonIgnore] public bool AlertsComplete => Segments.All(s => s.Alerts == s.Driving);
}

public sealed record RouteReport(int Route, bool Blocked, string[] Notices, Position[][] Geometry,
    double Meters, TimeSpan Driving, CandidateReport[] Candidates, bool ContinuousWarning)
{
    [JsonIgnore] public Itinerary? Source { get; init; }
    public bool BeyondSevenDays => Candidates.Length == 0;
    public Choice[] BestTimes => RouteComparison.Rank([this]);
}

public sealed record Choice(int Route, TimeSpan Shift, decimal Index);

public sealed record Diagnostics(int Cells, int Keys, int Samples, long Hits, long Misses, long ForecastCalls,
    int RoutingHttp, int AttributesHttp, int ForecastHttp, long? QueryCost, string Pavement, long Milliseconds,
    bool BudgetExhausted, string? MapErrorCode, TimeSpan? MapRetryAfter, int UnrequestedReferences,
    DateTimeOffset? MapFailureUtc = null, string? MapCorrelationSuffix = null)
{
    public string Policy { get; init; } = "hybrid-v1";
    public bool? AlertsComplete { get; init; }
    public int? MissingAlertDocuments { get; init; }
    public bool? AlertListingUnfinished { get; init; }
}

public sealed record AnalysisReport(RouteReport[] Routes, Choice[] Best, Diagnostics Diagnostics, string Advisory,
    ForecastProgress Progress);

public sealed record ForecastProgress(int Total, int Loaded, int Pending, string? Pause, DateTimeOffset? ResumeAt,
    Dictionary<string, int> Causes)
{
    internal static ForecastProgress Measure(IReadOnlyDictionary<ForecastKey, ForecastResult> data)
    {
        var groups = data.GroupBy(x => x.Key.Point).ToArray();
        var causes = data.Values.Where(x => x.Status != ForecastStatus.Fresh || x.Hour?.HasWeather != true)
            .GroupBy(x => x.Error != ForecastError.None ? x.Error.ToString() : x.Status == ForecastStatus.Fresh ? "NoFields" : x.Status.ToString())
            .ToDictionary(g => g.Key, g => g.Count());
        var pause = causes.ContainsKey("Unauthorized") || causes.ContainsKey("Forbidden") ? "access" :
            causes.ContainsKey("Budget") ? "budget" : causes.ContainsKey("RateLimited") ? "rate" : null;
        return new(groups.Length, groups.Count(g => g.All(x => x.Value is { Status: ForecastStatus.Fresh, Hour.HasWeather: true })),
            groups.Count(g => g.Any(x => Recoverable(x.Value))), pause, data.Values.Max(x => x.RetryAfterUtc), causes);
    }

    internal static bool Recoverable(ForecastResult f) => f.Error is ForecastError.Timeout or ForecastError.Transport or
        ForecastError.Unavailable or ForecastError.RateLimited or ForecastError.Budget;
}
