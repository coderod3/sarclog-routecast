using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;
using RouteCast.Api.Planning;
using RouteCast.Domain.Registry;

namespace RouteCast.Api.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Signup(string Name, string Email, string Password, [property: JsonRequired] AccountKind Kind,
    string Document, bool AcceptTerms, bool AcceptPrivacy);
public sealed record Credentials(string Email, string Password, bool Device = false);
public sealed record EmailRequest(string Email);
public sealed record LinkRequest(string Token);
public sealed record ResetRequest(string Token, string Password);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProfileForm(string Name, string? Phone);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PasswordForm(string Current, string Password);

public interface IEmailSender
{
    Task SendAsync(string email, Uri link, MailContext context, CancellationToken ct);
    Task QuotaAsync(string service, int percent, DateTimeOffset reset);
}

public sealed class LocalSink : IEmailSender
{
    public Task SendAsync(string email, Uri link, MailContext context, CancellationToken ct) => Task.CompletedTask;
    public Task QuotaAsync(string service, int percent, DateTimeOffset reset) => Task.CompletedTask;
}

public sealed class AccountService(RouteCastDbContext db, IPasswordHasher<User> hasher, IEmailSender mail,
    TimeProvider clock, AccountSettings settings)
{
    internal static string? Address(string? email)
    {
        string value = email?.Trim().ToLowerInvariant() ?? "";
        return value.Length <= 100 && value.All(char.IsAscii) &&
            MailAddress.TryCreate(value, out var address) && address.Address == value ? value : null;
    }

    internal static bool Strong(string? password) => password is { Length: >= 15 and <= 256 }
        && !string.IsNullOrWhiteSpace(password);
    internal static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private Uri Issue(Membership member, bool reset)
    {
        string token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        if (reset)
        {
            member.ResetHash = Digest(token);
            member.ResetExpiry = clock.GetUtcNow().AddMinutes(settings.ResetMinutes);
        }
        else
        {
            member.ConfirmationHash = Digest(token);
            member.ConfirmationExpiry = clock.GetUtcNow().AddMinutes(settings.ConfirmationMinutes);
        }
        return new Uri(settings.BaseUri, (reset ? "reset" : "confirm") + "#token=" + token);
    }

    public async Task<IResult> Register(Signup request, CancellationToken ct)
    {
        var email = Address(request.Email);
        var document = Registration.Document(request.Document);
        if (!request.AcceptTerms || !request.AcceptPrivacy || !Enum.IsDefined(request.Kind)
            || request.Name?.Trim().Length is not (> 0 and <= 100) || email == null || !Strong(request.Password)
            || document == null || request.Kind == AccountKind.Company && document.Length != 14
            || request.Kind == AccountKind.Independent && document.Length != 11)
            return Results.BadRequest();
        if (mail is LocalSink) return Results.StatusCode(503);
        var user = new User { Id = Guid.NewGuid(), Name = request.Name.Trim(), Email = email, Role = UserRole.Manager };
        user.PasswordHash = hasher.HashPassword(user, request.Password);
        var member = new Membership
        {
            User = user,
            Company = new Company { Name = user.Name, Kind = request.Kind, Document = document },
            AcceptedUtc = clock.GetUtcNow(),
            TermsVersion = settings.TermsVersion,
            PrivacyVersion = settings.PrivacyVersion
        };
        var link = Issue(member, false);
        db.Memberships.Add(member);
        await db.SaveChangesAsync(ct);
        await mail.SendAsync(email, link, new(user.Name), ct);
        return Results.StatusCode(201);
    }

    public async Task<IResult> Send(EmailRequest request, bool reset, CancellationToken ct)
    {
        var email = Address(request.Email);
        if (mail is LocalSink) return Results.StatusCode(503);
        var member = await db.Memberships.Include(m => m.User).FirstOrDefaultAsync(m =>
            m.User.Email == email && m.Active && m.Company.Active && m.Confirmed == reset && m.InvitationHash == null, ct);
        if (member != null)
        {
            var link = Issue(member, reset);
            await db.SaveChangesAsync(ct);
            await mail.SendAsync(member.User.Email, link, new(member.User.Name), ct);
        }
        return Results.Accepted();
    }

    public async Task<IResult> Confirm(LinkRequest request, CancellationToken ct)
    {
        if (request.Token?.Length != 43) return Results.BadRequest();
        var hash = Digest(request.Token);
        var now = clock.GetUtcNow();
        int changed = await db.Memberships.Where(m => m.ConfirmationHash == hash && m.ConfirmationExpiry > now
            && !m.Confirmed && m.Active && m.Company.Active).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.Confirmed, true).SetProperty(m => m.ConfirmationHash, (string?)null)
            .SetProperty(m => m.ConfirmationExpiry, (DateTimeOffset?)null), ct);
        return changed == 1 ? Results.NoContent() : Results.BadRequest();
    }

    public async Task<IResult> Reset(ResetRequest request, CancellationToken ct)
    {
        if (!Strong(request.Password) || request.Token?.Length != 43) return Results.BadRequest();
        var hash = Digest(request.Token);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var member = await db.Memberships.AsNoTracking().SingleOrDefaultAsync(m => m.ResetHash == hash, ct);
        if (member == null) return Results.BadRequest();
        var user = await db.Users.SingleAsync(u => u.Id == member.UserId, ct);
        var password = hasher.HashPassword(user, request.Password);
        var now = clock.GetUtcNow();
        var stamp = Guid.NewGuid();
        int changed = await db.Memberships.Where(m => m.UserId == user.Id && m.ResetHash == hash &&
            m.ResetExpiry > now && m.Active && m.Company.Active && m.Confirmed).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.ResetHash, (string?)null).SetProperty(m => m.ResetExpiry, (DateTimeOffset?)null)
            .SetProperty(m => m.Stamp, stamp), ct);
        if (changed != 1) return Results.BadRequest();
        user.PasswordHash = password;
        await KeepTrips(member, stamp, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private Task KeepTrips(Membership member, Guid stamp, CancellationToken ct) => db.Set<PlannedRoute>().Where(p =>
        p.CompanyId == member.CompanyId && p.DriverId == member.UserId && p.SharedStamp == member.Stamp)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.SharedStamp, stamp), ct);

    public async Task<IResult> Profile(Tenant tenant, CancellationToken ct) => Results.Ok(await db.Memberships
        .Where(m => m.UserId == tenant.UserId).Select(m => new { m.User.Name, m.User.Email, m.Phone, company = m.Company.Name }).SingleAsync(ct));

    public async Task<IResult> Rename(ProfileForm input, Tenant tenant, CancellationToken ct)
    {
        if (input.Name?.Trim().Length is not (> 0 and <= 100) || !Registration.Phone(input.Phone, out var phone)) return Results.BadRequest();
        var member = await db.Memberships.Include(m => m.User).SingleAsync(m => m.UserId == tenant.UserId, ct);
        member.User.Name = input.Name.Trim();
        member.Phone = phone;
        await db.SaveChangesAsync(ct);
        return await Renew(tenant, ct);
    }

    public async Task<IResult> ChangePassword(PasswordForm input, Tenant tenant, CancellationToken ct)
    {
        if (!Strong(input.Password) || input.Current?.Length is not (> 0 and <= 256)) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var member = await db.Memberships.Include(m => m.User).SingleAsync(m => m.UserId == tenant.UserId && m.Stamp == tenant.Stamp, ct);
        if (hasher.VerifyHashedPassword(member.User, member.User.PasswordHash, input.Current) == PasswordVerificationResult.Failed)
            return Results.BadRequest(new { error = "WrongPassword" });
        member.User.PasswordHash = hasher.HashPassword(member.User, input.Password);
        var stamp = Guid.NewGuid();
        await KeepTrips(member, stamp, ct);
        member.Stamp = tenant.Stamp = stamp;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Renew(tenant, ct);
    }

    public async Task<IResult> Renew(Tenant tenant, CancellationToken ct)
    {
        var member = await db.Memberships.AsNoTracking().Include(m => m.User).Include(m => m.Company)
            .SingleAsync(m => m.UserId == tenant.UserId && m.Stamp == tenant.Stamp, ct);
        return Results.Ok(new
        {
            accessToken = settings.Issue(member, clock.GetUtcNow(), tenant.Device),
            role = member.User.Role.ToString(),
            name = member.User.Name,
            company = member.Company.Name
        });
    }

    public async Task<IResult> Login(Credentials request, CancellationToken ct)
    {
        if (request.Password?.Length is not (> 0 and <= 256)) return Results.Unauthorized();
        var email = Address(request.Email);
        var member = await db.Memberships.AsNoTracking().Include(m => m.User).Include(m => m.Company)
            .SingleOrDefaultAsync(m => m.User.Email == email, ct);
        if (member == null || member.InvitationHash != null || hasher.VerifyHashedPassword(member.User, member.User.PasswordHash, request.Password)
            == PasswordVerificationResult.Failed) return Results.Unauthorized();
        if (!member.Active || !member.Company.Active)
            return Results.Json(new { message = "Conta inativa. Contate o gestor da empresa." }, statusCode: 403);
        if (!member.Confirmed || member.User.Role is not (UserRole.Manager or UserRole.Driver)) return Results.Unauthorized();
        return Results.Ok(new
        {
            accessToken = settings.Issue(member, clock.GetUtcNow(), request.Device),
            role = member.User.Role.ToString(),
            name = member.User.Name,
            company = member.Company.Name
        });
    }
}
