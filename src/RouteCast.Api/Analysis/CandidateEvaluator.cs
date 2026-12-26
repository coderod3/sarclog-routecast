using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Weather;

namespace RouteCast.Api.Analysis;

internal static class CandidateEvaluator
{
    public static CandidateReport Evaluate(AnalysisInput input, PreparedRoute route, TimeOption option,
        RoadClassification[] roads, WeatherEvidence weather)
    {
        var samples = option.Samples.ToLookup(s => s.SegmentIndex);
        var segments = route.Path.Segments.Select((segment, i) =>
            EvaluateSegment(input, segment, roads[i], [.. samples[i]], option.Grid, weather)).ToArray();
        var schedule = option.Schedule;
        bool comparable = schedule.Feasible && !route.Route.Blocked && route.Path.DisconnectedSections.IsEmpty &&
            segments.All(s => s.FreshEssential == s.Driving && s.Timing != TimingSource.Conflict &&
                s.Distance != DistanceSource.Conflict && s.ObservedLevel.HasValue);
        var report = new CandidateReport(schedule.Departure, schedule.Arrival, schedule.Shift, schedule.Feasible,
            [.. schedule.Events.Where(e => e.Activity != JourneyActivity.Driving)],
            ObservedRisk.Aggregate(segments.Select(s => (s.Driving, s.ObservedLevel))), comparable, false, segments,
            segments.Any(s => s.Forecasts.Any(f => f.Status == ForecastStatus.BeyondHorizon)));
        return report with { Confirmed = report.ApprovalEvidence && report.AlertsComplete };
    }

    private static SegmentReport EvaluateSegment(AnalysisInput input, DrivingSegment segment, RoadClassification road,
        WeatherSample[] samples, RouteSampling grid, WeatherEvidence weather)
    {
        TimeSpan available = default, fresh = default, alerts = default, offset = default;
        RiskLevel? maximum = null, peak = null;
        var records = new ForecastResult[samples.Length];
        var factors = new SegmentRiskResult?[samples.Length];
        bool sensitive = input.Cargo.TemperatureSensitivity != SensitivityLevel.Low, missingTemperature = false;
        for (int i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            var result = records[i] = WithNotice(weather.Forecasts[ForecastCollector.Key(sample)], weather.Alerts, sample, offset, grid);
            offset += sample.DrivingDuration;
            var h = result.Hour;
            missingTemperature |= sensitive && h != null && h.TemperatureCelsius == null;
            if (h?.HasWeather == true) available += sample.DrivingDuration;
            if (weather.Alerts?.Complete ?? (result.Status == ForecastStatus.Fresh && h?.OfficialWarning != null))
                alerts += sample.DrivingDuration;

            var conditions = new WeatherConditions(h?.PrecipitationMmPerHour, h?.WindKph, h?.VisibilityMeters,
                h?.TemperatureCelsius, h?.GustKph, result.Notice?.Color ?? h?.OfficialWarning);
            var hazard = SegmentRiskCalculator.MeteorologicalPeak(conditions, input.Cargo);
            if (result.Status == ForecastStatus.Fresh && h?.HasWeather == true && hazard != null) fresh += sample.DrivingDuration;
            if (peak == null || hazard > peak) peak = hazard;
            var risk = SegmentRiskCalculator.Calculate(new(conditions, road.Type, input.Vehicle, input.Cargo), road.PossibleTypes);
            if (h != null || risk.OverallLevel != null) factors[i] = risk;
            if (maximum == null || risk.OverallLevel > maximum) maximum = risk.OverallLevel;
        }
        return new(segment.ProviderMeters, segment.Duration, road, maximum, available, fresh, alerts, records,
            segment.DistanceSource, segment.Timing, true, peak, samples)
        { Factors = factors, MissingTemperature = missingTemperature };
    }

    private static ForecastResult WithNotice(ForecastResult result, InmetSnapshot? alerts, WeatherSample sample,
        TimeSpan offset, RouteSampling grid)
    {
        if (alerts == null) return result;
        var match = alerts.Match(sample, offset, grid);
        return result with
        {
            InmetUtc = match?.Retrieved ?? alerts.Retrieved,
            InmetComplete = alerts.Complete,
            Notice = match == null ? null : new(match.Id, match.Color, match.From, match.Until) { Source = match.Source },
            Hour = result.Hour == null ? null : result.Hour with
            { OfficialWarning = match?.Color ?? (alerts.Complete ? OfficialWeatherWarning.None : null) }
        };
    }
}

public static class RouteComparison
{
    public static Choice[] Rank(IEnumerable<RouteReport> reports)
    {
        var options = reports.Where(r => !r.Blocked).SelectMany(r => r.Candidates
            .Where(c => c.Comparable && c.Feasible && !c.BeyondHorizon && c.Risk.Index != null)
            .Select(c => (c.ApprovalEvidence, Choice: new Choice(r.Route, c.Shift, c.Risk.Index!.Value)))).ToArray();
        bool complete = options.Any(o => o.ApprovalEvidence);
        var ordered = options.Where(o => o.ApprovalEvidence || !complete).Select(o => o.Choice)
            .OrderBy(o => o.Index).ThenBy(o => o.Shift.Duration()).ToArray();
        return ordered.TakeWhile(o => o.Index == ordered[0].Index && o.Shift.Duration() == ordered[0].Shift.Duration()).ToArray();
    }
}
