using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Accounts;
using RouteCast.Api.Data;

namespace RouteCast.Api.Notifications;

public class PushDevice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string Secret { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTimeOffset Created { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var device = model.Entity<PushDevice>();
        device.HasKey(x => x.Id);
        device.Property(x => x.Endpoint).HasMaxLength(1024);
        device.Property(x => x.PublicKey).HasMaxLength(100);
        device.Property(x => x.Secret).HasMaxLength(40);
        device.Property(x => x.Label).HasMaxLength(60);
        device.HasIndex(x => x.Endpoint).IsUnique();
        device.HasOne<Membership>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record DeviceForm(string Endpoint, string PublicKey, string Secret, string? Label = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record DeviceRemoval(string Endpoint);

internal static class PushEndpoints
{
    private const int MaxDevices = 10;
    private static readonly string[] Services =
        ["fcm.googleapis.com", "push.services.mozilla.com", "push.apple.com", "notify.windows.com"];

    internal static bool Trusted(string? endpoint) => endpoint?.Length <= 1024 && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        uri is { Scheme: "https", IsDefaultPort: true, UserInfo: "" } && Services.Any(s => uri.Host == s || uri.Host.EndsWith("." + s, StringComparison.Ordinal));

    private static bool Decodes(string? value, int bytes)
    {
        try { return value?.Length <= 100 && WebEncoders.Base64UrlDecode(value).Length == bytes; }
        catch (FormatException) { return false; }
    }

    public static void MapPush(this RouteGroupBuilder members)
    {
        var group = members.MapGroup("/push");
        group.MapGet("/", async (Tenant tenant, RouteCastDbContext db, WebPush push, CancellationToken ct) => new
        {
            key = push.PublicKey,
            devices = await db.Set<PushDevice>().Where(d => d.UserId == tenant.UserId).OrderBy(d => d.Created)
                .Select(d => new { d.Id, d.Label, d.Created, d.Endpoint }).ToListAsync(ct)
        });
        group.MapPost("/", Register);
        group.MapPost("/remove", async (DeviceRemoval input, Tenant tenant, RouteCastDbContext db, CancellationToken ct) =>
        {
            await db.Set<PushDevice>().Where(d => d.UserId == tenant.UserId && d.Endpoint == input.Endpoint).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        group.MapPost("/test", async (Tenant tenant, WebPush push, CancellationToken ct) => push.PublicKey == null ? Results.StatusCode(503)
            : await push.SendAsync(tenant.UserId, new("Notificações ativadas", "Os avisos das suas viagens chegam por aqui.", "#/perfil", "teste"), null, ct)
                ? Results.NoContent() : Results.Conflict(new { error = "PushRejected" }));
    }

    private static async Task<IResult> Register(DeviceForm input, Tenant tenant, RouteCastDbContext db, WebPush push,
        TimeProvider clock, CancellationToken ct)
    {
        if (push.PublicKey == null) return Results.StatusCode(503);
        if (!Trusted(input.Endpoint) || !Decodes(input.PublicKey, 65) || !Decodes(input.Secret, 16)) return Results.BadRequest();
        var label = input.Label?.Trim() is { Length: > 0 and <= 60 } name ? name : "Aparelho";
        await db.Set<PushDevice>().Where(d => d.Endpoint == input.Endpoint).ExecuteDeleteAsync(ct);
        var old = await db.Set<PushDevice>().Where(d => d.UserId == tenant.UserId).OrderByDescending(d => d.Created)
            .Skip(MaxDevices - 1).Select(d => d.Id).ToListAsync(ct);
        if (old.Count > 0) await db.Set<PushDevice>().Where(d => old.Contains(d.Id)).ExecuteDeleteAsync(ct);
        db.Add(new PushDevice
        {
            UserId = tenant.UserId,
            Endpoint = input.Endpoint,
            PublicKey = input.PublicKey,
            Secret = input.Secret,
            Label = label,
            Created = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
