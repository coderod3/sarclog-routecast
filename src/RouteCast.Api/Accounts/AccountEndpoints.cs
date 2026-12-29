using RouteCast.Api.Planning;
using Microsoft.AspNetCore.Authentication;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using RouteCast.Api.Data;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Fleet;
using RouteCast.Api.Cargo;
using RouteCast.Api.Connections;
using RouteCast.Api.Billing;
using RouteCast.Api.Notifications;

namespace RouteCast.Api.Accounts;

public sealed class AccountSettings(string secret, Uri baseUri, string terms, string privacy, int confirmationMinutes, int resetMinutes)
{
    private const string Issuer = "routecast";
    private const string Audience = "routecast-registry";
    private static readonly TimeSpan ManagerSession = TimeSpan.FromMinutes(30), DriverSession = TimeSpan.FromDays(7);
    internal const string DeviceClaim = "device";
    private readonly SymmetricSecurityKey key = new(System.Text.Encoding.UTF8.GetBytes(secret));
    public Uri BaseUri { get; } = baseUri;
    public string TermsVersion { get; } = terms;
    public string PrivacyVersion { get; } = privacy;
    public int ConfirmationMinutes { get; } = confirmationMinutes;
    public int ResetMinutes { get; } = resetMinutes;

    public string Issue(Membership member, DateTimeOffset now, bool device = false) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer, Audience,
            [new("sub", member.UserId.ToString()), new("stamp", member.Stamp.ToString()), .. device ? [new Claim(DeviceClaim, "1")] : Array.Empty<Claim>()],
            now.UtcDateTime, now.Add(device || member.User.Role == UserRole.Driver ? DriverSession : ManagerSession).UtcDateTime, new(key, SecurityAlgorithms.HmacSha256)));

    public TokenValidationParameters Validation() => new()
    {
        ValidIssuer = Issuer,
        ValidAudience = Audience,
        IssuerSigningKey = key,
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.Zero
    };
}

public sealed class Tenant
{
    public Guid UserId { get; internal set; }
    public Guid Stamp { get; internal set; }
    public Guid Id { get; internal set; }
    public bool Device { get; internal set; }
}

public static class AccountEndpoints
{
    private const string Scheme = "RegistryBearer";
    public static void AddRouteCastPasswords(this IServiceCollection services)
    {
        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.Configure<PasswordHasherOptions>(o =>
        {
            o.CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3;
            o.IterationCount = 210_000;
        });
    }

    public static void AddRegistry(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection("Registry");
        var url = new Uri(section["BaseUrl"] ?? "https://localhost/");
        int confirmation = section.GetValue("ConfirmationMinutes", 1440), reset = section.GetValue("ResetMinutes", 30);
        var secret = config["Jwt:Key"];
        if (secret == null || System.Text.Encoding.UTF8.GetByteCount(secret) < 32)
            throw new InvalidOperationException("Jwt:Key requires at least 32 bytes.");
        if (url.Scheme != "https" || url.UserInfo != "" ||
            confirmation is <= 0 or > 10080 || reset is <= 0 or > 1440) throw new InvalidOperationException("Registry settings.");
        var settings = new AccountSettings(secret, url, section["TermsVersion"] ?? "local-test", section["PrivacyVersion"] ??
            "local-test", confirmation, reset);
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AccountService>();
        services.AddScoped<Tenant>();
        services.AddScoped<UserManagement>();
        services.AddPlanning(config);
        services.AddConnections(config);
        services.AddEmail(config);
        services.AddNotifications();
        services.AddBilling(config);
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = 429;
            static RateLimitPartition<string> Bucket(string key, int limit) =>
                RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                { PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                ctx.Request.Path.StartsWithSegments("/api/registry") ? Bucket("registry", 900)
                    : RateLimitPartition.GetNoLimiter("other"));
            options.AddPolicy("account", ctx => Bucket(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", 30));
            options.AddPolicy("member", ctx =>
            {
                var tenant = ctx.RequestServices.GetRequiredService<Tenant>();
                return tenant.UserId == Guid.Empty ? Bucket("unauth:" + ctx.Connection.RemoteIpAddress, 30)
                    : Bucket($"{tenant.Id}/{tenant.UserId}", 240);
            });
        });
        services.AddAuthentication().AddJwtBearer(Scheme, o =>
        {
            o.MapInboundClaims = false;
            o.IncludeErrorDetails = false;
            o.TokenValidationParameters = settings.Validation();
            o.Events = new JwtBearerEvents { OnTokenValidated = Verify };
        });
        services.AddAuthorizationBuilder()
            .AddPolicy("Member", p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser())
            .AddPolicy("Manager", p => p.AddAuthenticationSchemes(Scheme).RequireRole(nameof(UserRole.Manager)));
    }

    private static async Task Verify(TokenValidatedContext context)
    {
        if (!Guid.TryParse(context.Principal?.FindFirstValue("sub"), out var id) ||
            !Guid.TryParse(context.Principal?.FindFirstValue("stamp"), out var stamp))
        {
            context.Fail("Invalid session.");
            return;
        }
        var services = context.HttpContext.RequestServices;
        var db = services.GetRequiredService<RouteCastDbContext>();
        var member = await db.Memberships.AsNoTracking().Where(m => m.UserId == id && m.Stamp == stamp &&
            m.Confirmed && m.Active && m.Company.Active).Select(m => new { m.CompanyId, m.User.Role })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        if (member?.Role is not (UserRole.Manager or UserRole.Driver))
        {
            context.Fail("Invalid session.");
            return;
        }
        var tenant = services.GetRequiredService<Tenant>();
        tenant.Id = member.CompanyId;
        tenant.UserId = id;
        tenant.Stamp = stamp;
        tenant.Device = context.Principal!.HasClaim(AccountSettings.DeviceClaim, "1");
        context.Principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Role, member.Role.ToString())], Scheme));
    }

    public static void UseRegistryGuard(this WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments("/api/registry")) { await next(); return; }
            ctx.Response.Headers.CacheControl = "no-store";
            int size = ctx.Request.Path.StartsWithSegments("/api/registry/billing/webhook") ? 262144 : 16384;
            var limit = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = size;
            if (ctx.Request.ContentLength > size)
            { ctx.Response.StatusCode = 413; return; }
            try
            {
                if (!ctx.Request.Path.StartsWithSegments("/api/registry/accounts"))
                    await ctx.AuthenticateAsync(Scheme);
                await next();
            }
            catch (UnauthorizedAccessException) { ctx.Response.StatusCode = 403; }
            catch (DbUpdateConcurrencyException) { ctx.Response.StatusCode = 409; }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" })
            { ctx.Response.StatusCode = 409; }
            catch (BadHttpRequestException) { ctx.Response.StatusCode = 400; }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
            catch (Exception e) when (!ctx.Response.HasStarted)
            {
                app.Logger.LogError("Unhandled {Error} at {Path}\n{Trace}", e.GetType().Name, ctx.Request.Path, e.StackTrace);
                ctx.Response.StatusCode = 500;
            }
        });
        app.UseRateLimiter();
    }

    public static void MapRegistry(this WebApplication app)
    {
        var group = app.MapGroup("/api/registry");
        var accounts = group.MapGroup("/accounts").RequireRateLimiting("account");
        accounts.MapPost("/accept", (AcceptInvite input, UserManagement service, CancellationToken ct) => service.Accept(input, ct));
        accounts.MapPost("/signup", (Signup input, AccountService s, CancellationToken ct) => s.Register(input, ct));
        accounts.MapPost("/confirm", (LinkRequest input, AccountService s, CancellationToken ct) => s.Confirm(input, ct));
        accounts.MapPost("/login", (Credentials input, AccountService s, CancellationToken ct) => s.Login(input, ct));
        accounts.MapPost("/resend", (EmailRequest input, AccountService s, CancellationToken ct) => s.Send(input, false, ct));
        accounts.MapPost("/recover", (EmailRequest input, AccountService s, CancellationToken ct) => s.Send(input, true, ct));
        accounts.MapPost("/reset", (ResetRequest input, AccountService s, CancellationToken ct) => s.Reset(input, ct));
        group.MapGet("/me", (ClaimsPrincipal user) => new { role = user.FindFirstValue(ClaimTypes.Role) })
            .RequireAuthorization("Member").RequireRateLimiting("member");
        group.MapPost("/session", (AccountService s, Tenant tenant, CancellationToken ct) => s.Renew(tenant, ct))
            .RequireAuthorization("Member").RequireRateLimiting("member");
        var managers = group.MapGroup("").RequireAuthorization("Manager").RequireRateLimiting("member");
        var members = group.MapGroup("").RequireAuthorization("Member").RequireRateLimiting("member");
        members.MapGet("/profile", (AccountService s, Tenant tenant, CancellationToken ct) => s.Profile(tenant, ct));
        members.MapPut("/profile", (ProfileForm input, AccountService s, Tenant tenant, CancellationToken ct) => s.Rename(input, tenant, ct));
        members.MapPost("/profile/password", (PasswordForm input, AccountService s, Tenant tenant, CancellationToken ct) =>
            s.ChangePassword(input, tenant, ct));
        members.MapPush();
        members.MapTrips(managers);
        group.MapBilling(managers);
        managers.MapUsers();
        managers.MapPlanning();
        managers.MapConnections();
        managers.MapFleet();
        managers.MapCargo();
    }
}
