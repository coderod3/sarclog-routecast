using RouteCast.Api.Notifications;
using RouteCast.Api.Planning;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Planning;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using RouteCast.Api.Data;
using RouteCast.Api.Models;
using RouteCast.Api.Models.Enums;

namespace RouteCast.Api.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Invite(string Email, UserRole Role, Guid? PlanId = null, Guid? Approval = null,
    bool ConfirmReassignment = false, string? Phone = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record AcceptInvite(string Token, string Name, string Password, bool AcceptTerms, bool AcceptPrivacy);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record EditUser(UserRole Role, [property: JsonRequired] bool Active);

internal static class UserEndpoints
{
    internal static async Task<Company> LockCompany(this RouteCastDbContext db, Tenant tenant, CancellationToken ct)
    {
        var company = await db.Companies.FromSqlInterpolated(
            $"""SELECT * FROM "Companies" WHERE "Id" = {tenant.Id} FOR UPDATE""").SingleAsync(ct);
        if (!company.Active || !await db.Memberships.AnyAsync(m => m.CompanyId == tenant.Id &&
            m.UserId == tenant.UserId && m.Active && m.Confirmed && m.User.Role == UserRole.Manager &&
            m.Stamp == tenant.Stamp, ct)) throw new UnauthorizedAccessException();
        return company;
    }

    public static void MapUsers(this RouteGroupBuilder group)
    {
        group.MapGet("/users", (Tenant tenant, RouteCastDbContext db, CancellationToken ct) =>
            db.Memberships.Where(m => m.CompanyId == tenant.Id).OrderBy(m => m.User.Name)
                .Select(m => new { m.UserId, m.User.Name, m.User.Role, m.Active, m.Confirmed, m.Phone }).ToListAsync(ct));
        group.MapPost("/users/invite", (Invite input, UserManagement service, CancellationToken ct) => service.Send(input, ct));
        group.MapPut("/users/{id:guid}", (Guid id, EditUser input, UserManagement service, CancellationToken ct) =>
            service.Edit(id, input, ct));
    }
}

public class UserManagement(RouteCastDbContext db, Tenant tenant, IPasswordHasher<User> passwords,
    IEmailSender mail, AccountSettings settings, TimeProvider clock, Planner planner)
{
    public async Task<IResult> Send(Invite input, CancellationToken ct)
    {
        var email = AccountService.Address(input.Email);
        if (email == null || input.Role is not (UserRole.Driver or UserRole.Manager)) return Results.BadRequest();
        if (mail is LocalSink) return Results.StatusCode(503);
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var company = await db.LockCompany(tenant, ct);
        if (!Registration.Phone(input.Phone, out var phone))
            return Results.BadRequest();
        PlannedRoute? plan = null;
        if (input.PlanId.HasValue)
        {
            if (input.Role != UserRole.Driver || !input.ConfirmReassignment || input.Approval == null)
                return Results.BadRequest();
            plan = await db.Set<PlannedRoute>().AsNoTracking().SingleOrDefaultAsync(p => p.CompanyId == tenant.Id && p.Id == input.PlanId &&
                p.Approved == input.Approval && (p.Status == PlanStatus.Scheduled || p.Status == PlanStatus.Alert), ct);
            if (plan == null) return Results.NotFound();
        }
        var member = await db.Memberships.FromSqlInterpolated(
                $"""SELECT * FROM "Memberships" WHERE "CompanyId" = {tenant.Id} AND "InvitationHash" IS NOT NULL FOR UPDATE""")
            .Include(m => m.User).SingleOrDefaultAsync(m => m.User.Email == email && !m.Confirmed, ct);
        if (member == null)
        {
            if (await db.Users.AnyAsync(u => u.Email == email, ct)) return Results.Conflict();
            member = new Membership
            {
                Company = company,
                TermsVersion = "",
                PrivacyVersion = "",
                User = new User { Id = Guid.NewGuid(), Email = email, Name = "Pending" }
            };
            db.Add(member);
        }
        member.User.Role = input.Role;
        member.Phone = phone ?? member.Phone;
        member.InvitationHash = AccountService.Digest(token);
        member.InvitationExpiry = clock.GetUtcNow().AddMinutes(settings.ConfirmationMinutes);
        if (input.PlanId is Guid route)
        {
            await db.Set<RouteInvite>().Where(x => x.CompanyId == tenant.Id && x.PlanId == route && x.Hash != null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Hash, (string?)null), ct);
            db.Add(new RouteInvite
            {
                CompanyId = tenant.Id,
                PlanId = route,
                Approval = input.Approval!.Value,
                UserId = member.User.Id,
                Hash = AccountService.Digest("route/" + token),
                Expires = member.InvitationExpiry.Value
            });
            member.InvitationHash = AccountService.Digest("route-user/" + token);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await mail.SendAsync(email, new Uri(settings.BaseUri, (input.PlanId == null ? "invite" : "route-invite") + "#token=" + token),
            new(null, company.Name, plan == null ? null : Planner.Describe(plan), plan?.Departure), ct);
        return Results.Ok(new { member.UserId });
    }

    public async Task<IResult> Accept(AcceptInvite input, CancellationToken ct)
    {
        if (input.Token?.Length != 43 || !AccountService.Strong(input.Password) || !input.AcceptTerms ||
            !input.AcceptPrivacy || input.Name?.Trim().Length is not (> 0 and <= 100)) return Results.BadRequest();
        string hash = AccountService.Digest(input.Token);
        string routeHash = AccountService.Digest("route/" + input.Token);
        var link = await db.Set<RouteInvite>().SingleOrDefaultAsync(x => x.Hash == routeHash, ct);
        if (link != null) hash = AccountService.Digest("route-user/" + input.Token);
        var user = await db.Memberships.Where(m => m.InvitationHash == hash).Select(m => m.User).SingleOrDefaultAsync(ct);
        if (user == null) return Results.BadRequest();
        user.PasswordHash = passwords.HashPassword(user, input.Password);
        user.Name = input.Name.Trim();
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (link != null)
        {
            await db.Companies.FromSqlInterpolated(
                $"""SELECT * FROM "Companies" WHERE "Id" = {link.CompanyId} FOR UPDATE""").SingleAsync(ct);
            if (link.UserId != user.Id || link.Expires <= now || user.Role != UserRole.Driver ||
                !await db.Set<RouteInvite>().AsNoTracking().AnyAsync(x => x.Id == link.Id && x.Hash == routeHash, ct))
                return Results.BadRequest();
        }
        int n = await db.Memberships.Where(m => m.UserId == user.Id && m.Active && !m.Confirmed &&
            m.Company.Active && m.InvitationHash == hash && m.InvitationExpiry > now)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Confirmed, true)
                .SetProperty(m => m.InvitationHash, (string?)null).SetProperty(m => m.InvitationExpiry, (DateTimeOffset?)null)
                .SetProperty(m => m.TermsVersion, settings.TermsVersion).SetProperty(m => m.PrivacyVersion, settings.PrivacyVersion)
                .SetProperty(m => m.AcceptedUtc, now), ct);
        if (n != 1) return Results.BadRequest();
        if (link != null)
        {
            if (!await planner.AssignInvitation(link, ct)) return Results.Conflict();
            link.Accepted = now;
            link.Hash = null;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    public async Task<IResult> Edit(Guid id, EditUser input, CancellationToken ct)
    {
        if (input.Role is not (UserRole.Manager or UserRole.Driver)) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockCompany(tenant, ct);
        var members = db.Memberships.Where(m => m.CompanyId == tenant.Id && m.Confirmed);
        var member = await members.Include(m => m.User).SingleOrDefaultAsync(m => m.UserId == id, ct);
        if (member == null) return Results.NotFound();
        if ((!input.Active || input.Role != UserRole.Manager) && !await members.AnyAsync(m => m.UserId != id &&
                m.Active && m.User.Role == UserRole.Manager, ct)) return Results.Conflict();
        member.User.Role = input.Role;
        member.Active = input.Active;
        member.Stamp = Guid.NewGuid();
        await db.Set<PushDevice>().Where(d => d.UserId == id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
