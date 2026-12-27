using RouteCast.Api.Planning;
using RouteCast.Domain.Connections;

namespace RouteCast.Api.Connections;

internal static class ConnectionEndpoints
{
    public static void AddConnections(this IServiceCollection services, IConfiguration config)
    {
        var radius = config.GetValue("Registry:ConnectionRadiusKm", Compatibility.DefaultRadiusMeters / 1000);
        if (radius is not (> 0 and <= 200)) throw new InvalidOperationException("Invalid connection radius.");
        services.AddSingleton(new ConnectionSettings(radius * 1000));
        services.AddSingleton<ConnectionQueue>();
        services.AddScoped<ConnectionService>();
        services.AddTransient<ConnectionReview>();
        services.AddHostedService<ConnectionWorker>();
    }

    public static void MapConnections(this RouteGroupBuilder managers)
    {
        var group = managers.MapGroup("/connections");
        group.MapGet("/", (ConnectionService s, CancellationToken ct) => s.List(ct));
        group.MapGet("/history", (DateTimeOffset? from, DateTimeOffset? until, bool? csv, ConnectionService s, CancellationToken ct) =>
            s.History(from, until, csv == true, ct));
        group.MapGet("/{id:guid}", (Guid id, ConnectionService s, CancellationToken ct) => s.Detail(id, ct));
        group.MapPost("/{id:guid}/interest", (Guid id, ConnectionService s, CancellationToken ct) => s.Interest(id, ct));
        group.MapPost("/{id:guid}/answer", (Guid id, Answer input, ConnectionService s, CancellationToken ct) => s.Respond(id, input.Accept, ct));
        group.MapPost("/offers", (OfferForm input, ConnectionService s, CancellationToken ct) => s.Publish(input, ct));
        group.MapPut("/offers/{id:guid}", (Guid id, SpaceForm input, ConnectionService s, CancellationToken ct) => s.Resize(id, input, ct));
        group.MapPost("/offers/{id:guid}/refresh", (Guid id, ConnectionService s, CancellationToken ct) => s.Refresh(id, ct));
        group.MapDelete("/offers/{id:guid}", (Guid id, ConnectionService s, CancellationToken ct) => s.CloseOffer(id, ct));
        group.MapPost("/demands", (DemandForm input, ConnectionService s, CancellationToken ct) => s.Demand(null, input, ct));
        group.MapPut("/demands/{id:guid}", (Guid id, DemandForm input, ConnectionService s, CancellationToken ct) => s.Demand(id, input, ct));
        group.MapDelete("/demands/{id:guid}", (Guid id, ConnectionService s, CancellationToken ct) => s.CloseDemand(id, ct));
    }
}
