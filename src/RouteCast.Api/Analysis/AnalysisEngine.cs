using RouteCast.Api.Weather;

namespace RouteCast.Api.Analysis;

public interface IAnalysisEngine
{
    bool Ready { get; }
    Task<AnalysisReport> Run(AnalysisInput input, Itinerary[]? saved, CancellationToken ct);
}

public sealed class AnalysisEngine(AnalysisService service, IConfiguration config, TimeProvider clock) : IAnalysisEngine
{
    public bool Ready => !string.IsNullOrWhiteSpace(config["HereMaps:ApiKey"]) &&
        !string.IsNullOrWhiteSpace(config["VisualCrossing:ApiKey"]);

    public Task<AnalysisReport> Run(AnalysisInput input, Itinerary[]? saved, CancellationToken ct) => Ready
        ? service.AnalyzeAsync(input, clock.GetUtcNow(), ct, saved)
        : throw new InvalidOperationException("Provider credentials missing.");
}
