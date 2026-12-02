using System.Security.Claims;
using System.Text.Json;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Spaces;

public sealed class SpacesModule : FramilyModule
{
    public override string Name => "Spaces";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ISpaceAccess, SpaceAccess>();
        services.AddScoped<SpaceInviteService>();
        services.AddScoped<ISpaceInviteRegistration>(provider => provider.GetRequiredService<SpaceInviteService>());
        services.AddScoped<Accounts.IPersonalDataSource, SpacesPersonalData>();
    }

    public override void MapEndpoints(RouteGroupBuilder routes)
    {
        var invites = routes.MapGroup("/invites").RequireRateLimiting(Accounts.AccountsModule.AuthRateLimitPolicy);
        invites.MapGet("/{code}", PreviewInviteAsync);
        invites.MapPost("/{code}/join", JoinAsync).RequireAuthorization();

        var signedIn = routes.MapGroup("").RequireAuthorization();
        signedIn.MapPost("/", CreateSpaceAsync);
        signedIn.MapGet("/", ListSpacesAsync);

        var asMember = signedIn.MapGroup("/{id:guid}").RequireSpaceRole(SpaceRole.Member);
        asMember.MapGet("/", GetSpaceAsync);
        asMember.MapGet("/modules", ListModulesAsync);
        asMember.MapGet("/members", ListMembersAsync);
        asMember.MapPost("/leave", LeaveAsync).AllowWhenArchived();

        var asAdmin = signedIn.MapGroup("/{id:guid}").RequireSpaceRole(SpaceRole.Admin);
        asAdmin.MapPut("/", UpdateSpaceAsync);
        asAdmin.MapPut("/modules/{key}", SetModuleAsync);
        asAdmin.MapPost("/invites", CreateInviteAsync);
        asAdmin.MapGet("/invites", ListInvitesAsync);
        asAdmin.MapDelete("/invites/{inviteId:guid}", RevokeInviteAsync);
        asAdmin.MapDelete("/members/{userId:guid}", RemoveMemberAsync);

        var asOwner = signedIn.MapGroup("/{id:guid}").RequireSpaceRole(SpaceRole.Owner);
        asOwner.MapPut("/members/{userId:guid}/role", ChangeRoleAsync);
        asOwner.MapPost("/transfer-ownership", TransferOwnershipAsync);
    }

    private static Guid CurrentUserId(HttpContext http) =>
        Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(
        IAuditLog audit, string action, Guid actor, Guid spaceId, string targetType, string targetId, object? details, CancellationToken cancellationToken) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId, DetailsJson: details is null ? null : Json(details)),
            cancellationToken);

    private static async Task<IReadOnlyList<SpaceModuleState>> ModuleStatesAsync(FramilyDbContext db, Guid spaceId, SpaceType type, CancellationToken cancellationToken)
    {
        var stored = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => setting.SpaceId == spaceId)
            .ToDictionaryAsync(setting => setting.Key, setting => setting.Enabled, cancellationToken);
        return SpaceModuleCatalog.Keys
            .Select(key => new SpaceModuleState(key, stored.TryGetValue(key, out var enabled) ? enabled : SpaceModuleCatalog.IsEnabledByDefault(type, key)))
            .ToList();
    }

    private static async Task<SpaceDetail> DetailAsync(FramilyDbContext db, Guid spaceId, SpaceRole myRole, CancellationToken cancellationToken)
    {
        var space = await db.Spaces.AsNoTracking().FirstAsync(candidate => candidate.Id == spaceId, cancellationToken);
        var count = await db.SpaceMembers.CountAsync(member => member.SpaceId == spaceId, cancellationToken);
        var modules = await ModuleStatesAsync(db, spaceId, space.Type, cancellationToken);
        return new SpaceDetail(space.Id, space.Name, space.Description, space.Type.ToString(), space.CreatedAt, myRole.ToString(), count, modules, space.ArchivedAt, space.ArchivedAt is null ? "Active" : "Archived");
    }

    private static async Task<List<SpaceSummary>> SummariesAsync(FramilyDbContext db, Guid userId, Guid? onlySpaceId, CancellationToken cancellationToken)
    {
        var mine = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId && (onlySpaceId == null || member.SpaceId == onlySpaceId))
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => new { space.Id, space.Name, space.Type, member.Role, space.CreatedAt, space.ArchivedAt })
            .OrderByDescending(row => row.CreatedAt)
            .ToListAsync(cancellationToken);
        var ids = mine.Select(row => row.Id).ToList();
        var counts = await db.SpaceMembers
            .Where(member => ids.Contains(member.SpaceId))
            .GroupBy(member => member.SpaceId)
            .Select(group => new { SpaceId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.SpaceId, row => row.Count, cancellationToken);

        var result = new List<SpaceSummary>();
        foreach (var row in mine)
        {
            var preview = await db.SpaceMembers
                .AsNoTracking()
                .Where(member => member.SpaceId == row.Id)
                .OrderBy(member => member.JoinedAt)
                .Join(db.Users, member => member.UserId, user => user.Id, (member, user) => new MemberPreview(user.Id, user.DisplayName, user.AvatarKey != null))
                .Take(3)
                .ToListAsync(cancellationToken);
            result.Add(new SpaceSummary(row.Id, row.Name, row.Type.ToString(), counts.GetValueOrDefault(row.Id), row.Role.ToString(), preview, row.ArchivedAt, row.ArchivedAt is null ? "Active" : "Archived"));
        }

        return result;
    }

    private static async Task<IResult> CreateSpaceAsync(
        CreateSpaceRequest request, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim() ?? "";
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var errors = new Dictionary<string, string[]>();
        if (name.Length is < 1 or > 60)
        {
            errors["name"] = ["Name must be 1 to 60 characters."];
        }

        if (description is { Length: > 300 })
        {
            errors["description"] = ["Description must be at most 300 characters."];
        }

        if (!TryParseType(request.Type, out var type))
        {
            errors["type"] = ["Choose a valid space type."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var userId = CurrentUserId(http);
        if (type == SpaceType.Couple && await SpaceRules.IsInActiveCoupleAsync(db, userId, cancellationToken))
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_in_couple", "You are already part of a couple space.");
        }

        var now = clock.GetUtcNow();
        var space = new Space { Id = Guid.NewGuid(), Name = name, Description = description, Type = type, CreatedByUserId = userId, CreatedAt = now };
        db.Spaces.Add(space);
        db.SpaceMembers.Add(new SpaceMember { SpaceId = space.Id, UserId = userId, Role = SpaceRole.Owner, JoinedAt = now });
        foreach (var key in SpaceModuleCatalog.Keys)
        {
            db.SpaceModuleSettings.Add(new SpaceModuleSetting { SpaceId = space.Id, Key = key, Enabled = SpaceModuleCatalog.IsEnabledByDefault(type, key) });
        }

        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "space.created", userId, space.Id, "Space", space.Id.ToString(), new { type = type.ToString() }, cancellationToken);
        return Results.Created($"/api/spaces/{space.Id}", await DetailAsync(db, space.Id, SpaceRole.Owner, cancellationToken));
    }

    private static bool TryParseType(string? value, out SpaceType type)
    {
        type = default;
        var match = Enum.GetNames<SpaceType>().FirstOrDefault(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase));
        return match is not null && Enum.TryParse(match, out type);
    }

    private static async Task<IResult> ListSpacesAsync(HttpContext http, FramilyDbContext db, CancellationToken cancellationToken) =>
        Results.Ok(await SummariesAsync(db, CurrentUserId(http), null, cancellationToken));

    private static async Task<IResult> GetSpaceAsync(HttpContext http, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        return Results.Ok(await DetailAsync(db, membership.SpaceId, membership.Role, cancellationToken));
    }

    private static async Task<IResult> UpdateSpaceAsync(
        UpdateSpaceRequest request, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var name = request.Name?.Trim() ?? "";
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        var errors = new Dictionary<string, string[]>();
        if (name.Length is < 1 or > 60)
        {
            errors["name"] = ["Name must be 1 to 60 characters."];
        }

        if (description is { Length: > 300 })
        {
            errors["description"] = ["Description must be at most 300 characters."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var space = await db.Spaces.FirstAsync(candidate => candidate.Id == membership.SpaceId, cancellationToken);
        space.Name = name;
        space.Description = description;
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "space.updated", membership.UserId, space.Id, "Space", space.Id.ToString(), null, cancellationToken);
        return Results.Ok(await DetailAsync(db, space.Id, membership.Role, cancellationToken));
    }

    private static async Task<IResult> ListModulesAsync(HttpContext http, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        return Results.Ok(await ModuleStatesAsync(db, membership.SpaceId, membership.Type, cancellationToken));
    }

    private static async Task<IResult> SetModuleAsync(
        string key, SetModuleRequest request, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        if (!SpaceModuleCatalog.IsKnown(key))
        {
            return SpaceProblems.Problem(StatusCodes.Status404NotFound, "unknown_module", "This module does not exist.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Invalid("enabled", "Enabled is required.");
        }

        var setting = await db.SpaceModuleSettings.FirstOrDefaultAsync(
            candidate => candidate.SpaceId == membership.SpaceId && candidate.Key == key, cancellationToken);
        if (setting is null)
        {
            db.SpaceModuleSettings.Add(new SpaceModuleSetting { SpaceId = membership.SpaceId, Key = key, Enabled = enabled });
        }
        else
        {
            setting.Enabled = enabled;
        }

        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "space.module_changed", membership.UserId, membership.SpaceId, "Module", key, new { key, enabled }, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListMembersAsync(HttpContext http, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var members = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == membership.SpaceId)
            .Join(db.Users, member => member.UserId, user => user.Id, (member, user) => new { member, user })
            .OrderBy(row => row.member.Role == SpaceRole.Owner ? 0 : row.member.Role == SpaceRole.Admin ? 1 : 2)
            .ThenBy(row => row.member.JoinedAt)
            .Select(row => new SpaceMemberResponse(row.user.Id, row.user.DisplayName, row.user.AvatarKey != null, row.member.Role.ToString(), row.member.JoinedAt))
            .ToListAsync(cancellationToken);
        return Results.Ok(members);
    }

    private static async Task<IResult> ChangeRoleAsync(
        Guid userId, ChangeRoleRequest request, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        SpaceRole? role = string.Equals(request.Role, nameof(SpaceRole.Admin), StringComparison.OrdinalIgnoreCase) ? SpaceRole.Admin
            : string.Equals(request.Role, nameof(SpaceRole.Member), StringComparison.OrdinalIgnoreCase) ? SpaceRole.Member
            : null;
        if (role is null)
        {
            return Invalid("role", "Role must be Admin or Member.");
        }

        if (userId == membership.UserId)
        {
            return SpaceProblems.Problem(StatusCodes.Status400BadRequest, "invalid_target", "You cannot change your own role.");
        }

        var target = await db.SpaceMembers.FirstOrDefaultAsync(member => member.SpaceId == membership.SpaceId && member.UserId == userId, cancellationToken);
        if (target is null)
        {
            return SpaceProblems.Problem(StatusCodes.Status404NotFound, "member_not_found", "This person is not a member of the space.");
        }

        var previous = target.Role;
        target.Role = role.Value;
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(
            audit, "space.role_changed", membership.UserId, membership.SpaceId, "User", userId.ToString(),
            new { from = previous.ToString(), to = role.Value.ToString() }, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> RemoveMemberAsync(
        Guid userId, HttpContext http, FramilyDbContext db, IEnumerable<ISpaceMemberRemovalHook> removalHooks, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        if (userId == membership.UserId)
        {
            return SpaceProblems.Problem(StatusCodes.Status400BadRequest, "invalid_target", "Use leave to remove yourself.");
        }

        var target = await db.SpaceMembers.FirstOrDefaultAsync(member => member.SpaceId == membership.SpaceId && member.UserId == userId, cancellationToken);
        if (target is null)
        {
            return SpaceProblems.Problem(StatusCodes.Status404NotFound, "member_not_found", "This person is not a member of the space.");
        }

        if (membership.Role == SpaceRole.Admin && target.Role != SpaceRole.Member)
        {
            return SpaceProblems.Forbidden();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            db.SpaceMembers.Remove(target);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var hook in removalHooks)
            {
                await hook.OnMemberRemovedAsync(membership.SpaceId, userId, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        await AuditAsync(audit, SpaceInviteService.MemberRemovedAction, membership.UserId, membership.SpaceId, "User", userId.ToString(), null, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> LeaveAsync(
        HttpContext http, FramilyDbContext db, IEnumerable<ISpaceMemberRemovalHook> removalHooks, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var memberCount = await db.SpaceMembers.CountAsync(member => member.SpaceId == membership.SpaceId, cancellationToken);
        if (membership.Role == SpaceRole.Owner && memberCount > 1 && !membership.Archived)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "last_owner", "Transfer ownership before leaving this space.");
        }

        if (memberCount <= 1)
        {
            await db.Spaces.Where(space => space.Id == membership.SpaceId).ExecuteDeleteAsync(cancellationToken);
        }
        else
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.SpaceMembers
                .Where(member => member.SpaceId == membership.SpaceId && member.UserId == membership.UserId)
                .ExecuteDeleteAsync(cancellationToken);
            foreach (var hook in removalHooks)
            {
                await hook.OnMemberRemovedAsync(membership.SpaceId, membership.UserId, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        await AuditAsync(
            audit, "space.member_left", membership.UserId, membership.SpaceId, "User", membership.UserId.ToString(),
            new { spaceDeleted = memberCount <= 1 }, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> TransferOwnershipAsync(
        TransferOwnershipRequest request, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        if (request.UserId is not { } userId)
        {
            return Invalid("userId", "userId is required.");
        }

        if (userId == membership.UserId)
        {
            return SpaceProblems.Problem(StatusCodes.Status400BadRequest, "invalid_target", "You already own this space.");
        }

        var members = await db.SpaceMembers
            .Where(member => member.SpaceId == membership.SpaceId && (member.UserId == userId || member.UserId == membership.UserId))
            .ToListAsync(cancellationToken);
        var target = members.FirstOrDefault(member => member.UserId == userId);
        var current = members.FirstOrDefault(member => member.UserId == membership.UserId);
        if (target is null || current is null)
        {
            return SpaceProblems.Problem(StatusCodes.Status404NotFound, "member_not_found", "This person is not a member of the space.");
        }

        target.Role = SpaceRole.Owner;
        current.Role = SpaceRole.Admin;
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "space.ownership_transferred", membership.UserId, membership.SpaceId, "User", userId.ToString(), null, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateInviteAsync(
        [FromBody] CreateSpaceInviteRequest? request,
        HttpContext http,
        SpaceInviteService invites,
        IConfiguration configuration,
        IAuditLog audit,
        CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var maxUses = request?.MaxUses ?? 1;
        var expiresInDays = request?.ExpiresInDays ?? 7;
        var errors = new Dictionary<string, string[]>();
        if (maxUses is < 1 or > 50)
        {
            errors["maxUses"] = ["Max uses must be between 1 and 50."];
        }

        if (expiresInDays is < 1 or > 30)
        {
            errors["expiresInDays"] = ["Expiry must be between 1 and 30 days."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var invite = await invites.CreateAsync(membership.SpaceId, membership.UserId, maxUses, expiresInDays, cancellationToken);
        await AuditAsync(
            audit, "space.invite_created", membership.UserId, membership.SpaceId, "SpaceInvite", invite.Id.ToString(),
            new { invite.MaxUses, expiresInDays }, cancellationToken);
        var baseUrl = (configuration["Accounts:WebBaseUrl"] ?? "http://localhost:3000").TrimEnd('/');
        var link = $"{baseUrl}/join/{invite.Code}";
        return Results.Created(
            $"/api/spaces/{membership.SpaceId}/invites/{invite.Id}",
            new { invite.Id, invite.Code, Link = link, invite.ExpiresAt, invite.MaxUses });
    }

    private static async Task<IResult> ListInvitesAsync(HttpContext http, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var invites = await db.SpaceInvites
            .AsNoTracking()
            .Where(invite => invite.SpaceId == membership.SpaceId)
            .OrderByDescending(invite => invite.CreatedAt)
            .Take(100)
            .GroupJoin(db.Users, invite => invite.CreatedByUserId, user => user.Id, (invite, users) => new { invite, users })
            .SelectMany(row => row.users.DefaultIfEmpty(), (row, user) => new SpaceInviteSummary(
                row.invite.Id, row.invite.ExpiresAt, row.invite.MaxUses, row.invite.UsedCount, row.invite.RevokedAt != null, user == null ? "" : user.DisplayName))
            .ToListAsync(cancellationToken);
        return Results.Ok(invites);
    }

    private static async Task<IResult> RevokeInviteAsync(
        Guid inviteId, HttpContext http, FramilyDbContext db, TimeProvider clock, IAuditLog audit, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var now = clock.GetUtcNow();
        var exists = await db.SpaceInvites.AnyAsync(invite => invite.Id == inviteId && invite.SpaceId == membership.SpaceId, cancellationToken);
        if (!exists)
        {
            return SpaceProblems.NotFound();
        }

        var revoked = await db.SpaceInvites
            .Where(invite => invite.Id == inviteId && invite.SpaceId == membership.SpaceId && invite.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(invite => invite.RevokedAt, now), cancellationToken);
        if (revoked == 1)
        {
            await AuditAsync(audit, "space.invite_revoked", membership.UserId, membership.SpaceId, "SpaceInvite", inviteId.ToString(), null, cancellationToken);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> PreviewInviteAsync(string code, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var hash = SpaceInviteService.Hash(code);
        var now = clock.GetUtcNow();
        var found = await db.SpaceInvites
            .AsNoTracking()
            .Where(candidate => candidate.CodeHash == hash && candidate.RevokedAt == null)
            .Select(candidate => new
            {
                candidate.SpaceId,
                candidate.CreatedByUserId,
                Usable = candidate.ExpiresAt > now && candidate.UsedCount < candidate.MaxUses,
            })
            .FirstOrDefaultAsync(cancellationToken);
        var alreadyMember = false;
        if (found is not null
            && http.User.Identity?.IsAuthenticated == true
            && Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var viewerId))
        {
            alreadyMember = await db.SpaceMembers.AnyAsync(member => member.SpaceId == found.SpaceId && member.UserId == viewerId, cancellationToken);
        }

        var invite = found is not null && (found.Usable || alreadyMember) ? found : null;
        var space = invite is null
            ? null
            : await db.Spaces.AsNoTracking().Where(candidate => candidate.Id == invite.SpaceId).Select(candidate => new { candidate.Name, candidate.Type }).FirstOrDefaultAsync(cancellationToken);
        if (invite is null || space is null)
        {
            return InviteInvalid();
        }

        var count = await db.SpaceMembers.CountAsync(member => member.SpaceId == invite.SpaceId, cancellationToken);
        var inviter = await db.Users.AsNoTracking().Where(user => user.Id == invite.CreatedByUserId).Select(user => user.DisplayName).FirstOrDefaultAsync(cancellationToken);
        return Results.Ok(new SpaceInvitePreview(space.Name, space.Type.ToString(), count, inviter ?? "", alreadyMember));
    }

    private static IResult InviteInvalid() =>
        SpaceProblems.Problem(StatusCodes.Status404NotFound, "invite_invalid", "This invitation is invalid, expired or already used.");

    private static async Task<IResult> JoinAsync(
        string code, HttpContext http, SpaceInviteService invites, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId(http);
        var result = await invites.JoinAsync(code, userId, cancellationToken);
        switch (result.Outcome)
        {
            case JoinOutcome.Invalid:
                return InviteInvalid();
            case JoinOutcome.Full:
                var isCouple = await db.Spaces.AsNoTracking().AnyAsync(space => space.Id == result.SpaceId && space.Type == SpaceType.Couple, cancellationToken);
                return isCouple
                    ? SpaceProblems.Problem(StatusCodes.Status409Conflict, "couple_full", "A couple space has exactly two members.")
                    : SpaceProblems.Problem(StatusCodes.Status409Conflict, "space_full", "This space is full.");
            case JoinOutcome.AlreadyInCouple:
                return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_in_couple", "You are already part of a couple space.");
            default:
                var summary = (await SummariesAsync(db, userId, result.SpaceId, cancellationToken)).Single();
                return Results.Ok(summary);
        }
    }
}
