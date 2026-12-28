using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Pavement;

public sealed record PavementResult(Dictionary<string, bool> Values, string Status, int Calls)
{
    public Dictionary<string, PavementPiece[]> Intervals { get; init; } = [];
    public DateTimeOffset? FailureUtc { get; init; }
    public string? CorrelationSuffix { get; init; }
    public TimeSpan? RetryAfter { get; init; }
    public string? ErrorCode { get; init; }
    public int Unrequested { get; init; }
}

public interface IPavementProvider
{
    string Name { get; }
    Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct);
}

public class RoadSurface
{
    public string SegmentRef { get; set; } = "";
    public string Pieces { get; set; } = "";
    public DateTimeOffset ExpiresUtc { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var row = model.Entity<RoadSurface>();
        row.HasKey(x => x.SegmentRef);
        row.Property(x => x.SegmentRef).HasMaxLength(1024);
        row.Property(x => x.Pieces).HasColumnType("jsonb");
        row.HasIndex(x => x.ExpiresUtc);
    }
}

public interface IPavementStore
{
    Task<Dictionary<string, PavementPiece[]>> LoadAsync(IReadOnlyCollection<string> references, CancellationToken ct);
    Task SaveAsync(IReadOnlyDictionary<string, PavementPiece[]> pieces, CancellationToken ct);
}

public sealed class PavementStore(IServiceScopeFactory scopes, TimeProvider clock) : IPavementStore
{
    public async Task<Dictionary<string, PavementPiece[]>> LoadAsync(IReadOnlyCollection<string> references, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var now = clock.GetUtcNow();
        var ids = references.ToArray();
        return (await db.Set<RoadSurface>().AsNoTracking().Where(x => ids.Contains(x.SegmentRef) && x.ExpiresUtc > now).ToListAsync(ct))
            .ToDictionary(x => x.SegmentRef, x => JsonSerializer.Deserialize<PavementPiece[]>(x.Pieces)!);
    }

    public async Task SaveAsync(IReadOnlyDictionary<string, PavementPiece[]> pieces, CancellationToken ct)
    {
        if (pieces.Count == 0) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RouteCastDbContext>();
        var now = clock.GetUtcNow();
        var rows = pieces.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
        var references = rows.Select(p => p.Key).ToArray();
        var values = rows.Select(p => JsonSerializer.Serialize(p.Value)).ToArray();
        var expirations = rows.Select(p => now.AddDays(PavementSource.Known(p.Value) ? 30 : 1).ToUniversalTime()).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RoadSurface" ("SegmentRef", "Pieces", "ExpiresUtc")
            SELECT r, p::jsonb, e FROM unnest({references}, {values}, {expirations}) AS t(r, p, e)
            ON CONFLICT ("SegmentRef") DO UPDATE SET "Pieces" = excluded."Pieces", "ExpiresUtc" = excluded."ExpiresUtc"
            """, ct);
    }
}

public sealed class PavementCooldown(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> until = new();
    public bool Active(string provider) => until.TryGetValue(provider, out var at) && clock.GetUtcNow() < at;
    public void Start(string provider, TimeSpan? wait) =>
        until[provider] = clock.GetUtcNow() + (wait > TimeSpan.Zero && wait < TimeSpan.FromHours(1) ? wait.Value : TimeSpan.FromMinutes(10));
}

public sealed class PavementSource(IReadOnlyList<IPavementProvider> providers, IPavementStore? store, PavementCooldown cooldown)
{
    internal static bool Known(PavementPiece[] pieces) => pieces.All(p => p.Paved != null && !p.Conflict);

    // A própria rota da HERE marca onde o piso deixa de ser pavimentado. As outras fontes cobrem os trechos sem essa resposta.
    private static Dictionary<string, PavementPiece[]> Reported(IReadOnlyList<RouteSection> sections) =>
        sections.SelectMany(s => s.Spans).Where(s => s.SegmentRef != null && s.Attributes is { IsDefault: false })
            .GroupBy(s => s.SegmentRef!).ToDictionary(g => g.Key, g => new PavementPiece[]
            { new(0, 1, !g.Any(s => s.Attributes!.Value.Contains("dirtRoad")), false, "HERE") });

    public async Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, CancellationToken deadline)
    {
        var references = sections.SelectMany(s => s.Spans).Select(s => s.SegmentRef).OfType<string>().ToHashSet();
        if (references.Count == 0) return new([], "NoReferences", 0);
        var found = Reported(sections);
        var status = new List<string>();
        if (found.Count > 0) status.Add("HERE Route");
        var pending = references.Where(r => !found.ContainsKey(r)).ToArray();
        PavementResult? failure = null;
        int calls = 0;
        try
        {
            if (store != null && pending.Length > 0)
                try
                {
                    var saved = await store.LoadAsync(pending, deadline);
                    foreach (var (reference, pieces) in saved) found[reference] = pieces;
                    if (saved.Count > 0) status.Add("Cache");
                }
                catch (System.Data.Common.DbException) { status.Add("Cache Unavailable"); }
            foreach (var provider in providers)
            {
                var wanted = references.Where(r => !found.ContainsKey(r)).ToHashSet();
                if (wanted.Count == 0) break;
                if (cooldown.Active(provider.Name)) { status.Add(provider.Name + " Paused"); continue; }
                var answer = await provider.GetAsync(sections, wanted, deadline);
                calls += answer.Calls;
                status.Add($"{provider.Name} {answer.Status}");
                if (answer.Status is "HTTP 401" or "HTTP 403" or "HTTP 429")
                {
                    cooldown.Start(provider.Name, answer.RetryAfter);
                    failure ??= answer;
                }
                var usable = answer.Intervals.Where(p => p.Value.Any(x => x.Paved != null)).ToDictionary();
                foreach (var (reference, pieces) in usable) found[reference] = pieces;
                if (store != null && usable.Count > 0)
                    try { await store.SaveAsync(usable, CancellationToken.None); }
                    catch (System.Data.Common.DbException) { status.Add("Cache Unavailable"); }
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { status.Add("Timeout"); }
        return new([], string.Join(" · ", status.Distinct()), calls)
        {
            Intervals = found,
            Unrequested = references.Count - found.Count,
            ErrorCode = failure?.ErrorCode,
            RetryAfter = failure?.RetryAfter,
            FailureUtc = failure?.FailureUtc,
            CorrelationSuffix = failure?.CorrelationSuffix
        };
    }
}
