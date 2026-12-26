using System.Diagnostics;
using RouteCast.Api.Pavement;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Analysis;

public sealed class AnalysisService(IRouteSource routes, PavementSource pavement, ForecastCollector weather, AnalysisLimits limits)
{
    private const string Advisory = "Apoio à decisão. Confirme descanso anterior e disponibilidade. Espera, carga e " +
        "descarga não estimadas. Amostragem aproximada. Sem confirmação de alertas quando a cobertura é incompleta.";

    public async Task<AnalysisReport> AnalyzeAsync(AnalysisInput input, DateTimeOffset reference,
        CancellationToken token, Itinerary[]? saved = null)
    {
        Validate(input, reference);
        token.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(limits.TimeoutSeconds));

        var paths = saved ?? await routes.RoutesAsync(input, deadline.Token).WaitAsync(deadline.Token);
        if (paths.Length is < 1 or > 3) throw new InvalidDataException("Unexpected route count.");
        var prepared = paths.Select(p => RoutePreparation.Prepare(p, input, reference, limits.MaxVertices)).ToArray();
        var keys = ForecastCollector.Prioritize(prepared);

        var meter = new ForecastMeter();
        var surfaceTask = pavement.GetAsync(prepared.Where(p => p.Options.Any(o => o.Samples.Length > 0))
            .SelectMany(p => p.Route.Sections).ToArray(), deadline.Token);
        var weatherTask = weather.ReadAsync(keys, limits.MaxForecastCalls, meter, deadline.Token,
            TimeSpan.FromSeconds(limits.TimeoutSeconds) - timer.Elapsed);
        await Task.WhenAll(surfaceTask, weatherTask);
        token.ThrowIfCancellationRequested();
        var surface = await surfaceTask;
        var evidence = await weatherTask;

        var reports = prepared.Select((p, index) =>
        {
            token.ThrowIfCancellationRequested();
            var roads = p.Path.Segments.IsEmpty ? []
                : RoadClassification.ForRoute(p.Route.Sections, p.Path, surface.Values, surface.Intervals);
            var driving = TimeSpan.FromTicks(p.Path.Segments.Sum(s => s.Duration.Ticks));
            return new RouteReport(index, p.Route.Blocked, p.Route.Notices,
                p.Path.Segments.IsEmpty ? [] : p.Route.Sections.Select(s => s.Geometry.ToArray()).ToArray(),
                p.Path.ProviderMeters, driving,
                p.Options.Select(o => CandidateEvaluator.Evaluate(input, p, o, roads, evidence)).ToArray(),
                !input.WithStops && driving > TimeSpan.FromMinutes(330))
            { Source = p.Route };
        }).ToArray();
        return new(reports, RouteComparison.Rank(reports), new(keys.Select(k => k.Point).Distinct().Count(), keys.Length,
            prepared.Sum(p => p.Options.Sum(o => o.Samples.Length)), meter.Hits, meter.Misses, meter.Calls,
            saved == null ? 1 : 0, surface.Calls, meter.Http, meter.KnownCosts == 0 ? null : meter.Cost, surface.Status,
            timer.ElapsedMilliseconds, evidence.Forecasts.Values.Any(f => f.Error == ForecastError.Budget),
            surface.ErrorCode, surface.RetryAfter, surface.Unrequested, surface.FailureUtc, surface.CorrelationSuffix)
        {
            AlertsComplete = evidence.Alerts?.Complete,
            MissingAlertDocuments = evidence.Alerts?.MissingDocuments,
            AlertListingUnfinished = evidence.Alerts?.ListingUnfinished
        }, Advisory, ForecastProgress.Measure(evidence.Forecasts));
    }

    private static void Validate(AnalysisInput input, DateTimeOffset reference)
    {
        ArgumentNullException.ThrowIfNull(input);
        static bool Valid(Position p) => p.Latitude is >= -89 and <= 89 && p.Longitude is >= -180 and <= 180;
        if (!Valid(input.Origin) || !Valid(input.Destination) || input.Via?.All(Valid) == false ||
            input.Truck is not
            {
                HeightCm: > 0 and <= 1000, LengthCm: > 0 and <= 10000, WidthCm: > 0 and <= 1000,
                CurrentWeightKg: > 0, GrossWeightKg: <= 1000000
            } t || t.CurrentWeightKg > t.GrossWeightKg ||
            input.Vehicle == null || input.Cargo == null || !Enum.IsDefined(input.Vehicle.BodyType) ||
            !input.Cargo.IsValid() || input.DailyHours is < 1 or > 24 || input.Planned.Year is < 2 or > 9998 ||
            (input.Planned - reference).Duration() > TimeSpan.FromDays(365) || input.WindowHours is < 0 or > 6 ||
            RouteSegmenter.Distance(input.Origin, input.Destination) < 1)
            throw new ArgumentException("Invalid analysis input.");
    }
}
