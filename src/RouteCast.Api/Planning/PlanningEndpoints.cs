using RouteCast.Api.Fleet;
using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Planning;

internal static class PlanningEndpoints
{
    public static void AddPlanning(this IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<AnalysisArchive>();
        services.AddScoped<Planner>();
        services.AddTransient<Dispatcher>();
        services.AddTransient<Maintenance>();
        services.AddSingleton(OperationSettings.Read(config));
        services.AddScoped<IRouteLinks, RouteLinks>();
        services.AddSingleton(TimeZoneInfo.FindSystemTimeZoneById(config["Registry:Calendar"] ?? "America/Sao_Paulo"));
    }

    public static void MapPlanning(this RouteGroupBuilder managers)
    {
        var group = managers.MapGroup("/plans");
        group.MapPost("/", (Draft input, Planner p, CancellationToken ct) => p.Save(null, 0, input, ct));
        group.MapPut("/{id:guid}", (Guid id, long version, Draft input, Planner p, CancellationToken ct) =>
            p.Save(id, version, input, ct));
        group.MapPost("/{id:guid}/analyze", (Guid id, Calculation input, Planner p, CancellationToken ct) =>
            p.Calculate(id, input, null, false, ct));
        group.MapPost("/{id:guid}/refresh", (Guid id, Calculation input, Planner p, CancellationToken ct) =>
            p.Calculate(id, input, null, true, ct));
        group.MapPost("/{id:guid}/reschedule", (Guid id, Reschedule input, Planner p, CancellationToken ct) =>
            p.Calculate(id, new(input.Version, input.Key), input, false, ct));
        group.MapPost("/{id:guid}/approve", (Guid id, Decision input, Planner p, CancellationToken ct) =>
            p.Decide(id, input.Version, input, ct));
        group.MapPost("/{id:guid}/cancel", (Guid id, long version, Planner p, CancellationToken ct) =>
            p.Decide(id, version, null, ct));
        group.MapGet("/", (int? page, PlanStatus? status, RiskLevel? risk, DateOnly? day, Planner p, CancellationToken ct) =>
            p.List(page ?? 1, status, risk, day, ct));
        group.MapGet("/{id:guid}", (Guid id, Planner p, CancellationToken ct) => p.Detail(id, ct));
        group.MapGet("/{id:guid}/analyses", (Guid id, int? page, Planner p, CancellationToken ct) =>
            p.History(id, page ?? 1, ct));
        group.MapGet("/{id:guid}/analyses/{analysisId:guid}", (Guid id, Guid analysisId, int? page, Planner p, CancellationToken ct) =>
            p.Options(id, analysisId, page ?? 1, ct));
        group.MapGet("/{id:guid}/options/{optionId:guid}", (Guid id, Guid optionId, Planner p, CancellationToken ct) =>
            p.Itinerary(id, optionId, ct));
        group.MapGet("/{id:guid}/analyses/{analysisId:guid}/report", (Guid id, Guid analysisId, Planner p, CancellationToken ct) =>
            p.Report(id, analysisId, ct));
        group.MapPost("/{id:guid}/options/{optionId:guid}/summary", (Guid id, Guid optionId, Planner p,
            Providers.TravelSummary text, CancellationToken ct) => p.Describe(id, optionId, text, ct));
        group.MapGet("/usage", (Planner p, CancellationToken ct) => p.Usage(ct));

        var workspace = managers.MapGroup("/product");
        workspace.MapGet("/catalog", (Planner p, Providers.IApiQuota quota, IConfiguration config, CancellationToken ct) =>
            p.Catalog(quota, config, ct));
        workspace.MapPut("/journey", (JourneyRules data, Planner p, CancellationToken ct) => p.Journey(data, ct));
        workspace.MapPut("/contact", (ContactForm data, Planner p, CancellationToken ct) => p.Contact(data, ct));
        workspace.MapPut("/notices", (NoticeRules data, Planner p, CancellationToken ct) => p.Notices(data, ct));
        workspace.MapGet("/places", (string q, Providers.Geocoder places, CancellationToken ct) => places.Search(q, ct));
        workspace.MapPut("/vehicles/{id:guid}", (Guid id, Dimensions data, Planner p, CancellationToken ct) => p.Technical(id, data, ct));
        workspace.MapGet("/draft/{id:guid}", (Guid id, Planner p, CancellationToken ct) => p.Resume(id, ct));
        workspace.MapPost("/draft", (PlanForm data, Guid? id, long? version, Planner p, CancellationToken ct) =>
            p.Submit(data, id, version, ct));
        workspace.MapGet("/recent", (int? page, PlanStatus[]? status, Planner p, CancellationToken ct) =>
            p.Recent(page ?? 1, status ?? [], ct));
    }
}
