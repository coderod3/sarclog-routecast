using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using RouteCast.Api.Data;

namespace RouteCast.Api.Hosting;

public static class RequiredSettings
{
    public static void Validate(IConfiguration config, IHostEnvironment environment)
    {
        string[] required = environment.IsDevelopment() ? ["ConnectionStrings:DefaultConnection", "Jwt:Key"] :
            ["ConnectionStrings:DefaultConnection", "Jwt:Key", "HereMaps:ApiKey", "VisualCrossing:ApiKey",
             "Registry:BaseUrl", "Registry:TermsVersion", "Registry:PrivacyVersion"];
        var missing = required.Where(name => string.IsNullOrWhiteSpace(config[name])).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException("Missing configuration: " + string.Join(", ", missing));
        if (Encoding.UTF8.GetByteCount(config["Jwt:Key"]!) < 32)
            throw new InvalidOperationException("Jwt:Key requires at least 32 bytes.");
    }
}

public static class HostingEndpoints
{
    public static void MapHealth(this WebApplication app) => app.MapGet("/health", async (RouteCastDbContext db, CancellationToken ct) =>
    {
        try
        {
            return (await db.Database.GetPendingMigrationsAsync(ct)).Any()
                ? Results.Json(new { status = "PendingMigration" }, statusCode: 503) : Results.Ok(new { status = "Healthy" });
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return Results.Json(new { status = "DatabaseUnavailable" }, statusCode: 503); }
    }).ExcludeFromDescription();

    public static void MapWebApp(this WebApplication app)
    {
        if (app.Configuration["App:WebRoot"] is not { Length: > 0 } folder) return;
        var root = Path.GetFullPath(folder, app.Environment.ContentRootPath);
        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/app"), web =>
        {
            web.Use((ctx, next) =>
            {
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self' 'unsafe-inline'; " +
                    "img-src 'self' data: https://tile.openstreetmap.org https://api.maptiler.com; frame-ancestors 'none'";
                return next(ctx);
            });
            web.UseStaticFiles(new StaticFileOptions { RequestPath = "/app", FileProvider = new PhysicalFileProvider(root) });
        });
        foreach (var path in new[] { "/app", "/app/confirm", "/app/reset", "/app/invite", "/app/route-invite" })
            app.MapGet(path, () => Results.File(Path.Combine(root, "index.html"), "text/html; charset=utf-8")).ExcludeFromDescription();
    }
}
