using System.Security.Claims;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Spaces;

public sealed record SpaceMembership(Guid SpaceId, Guid UserId, SpaceRole Role, SpaceType Type, bool Archived = false);

public interface ISpaceAccess
{
    Task<SpaceMembership?> GetMembershipAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken);

    Task<bool> IsModuleEnabledAsync(SpaceMembership membership, string moduleKey, CancellationToken cancellationToken);
}

public sealed class SpaceAccess(FramilyDbContext db) : ISpaceAccess
{
    public async Task<SpaceMembership?> GetMembershipAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken) =>
        await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && member.UserId == userId)
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => new SpaceMembership(space.Id, member.UserId, member.Role, space.Type, space.ArchivedAt != null))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> IsModuleEnabledAsync(SpaceMembership membership, string moduleKey, CancellationToken cancellationToken)
    {
        if (!SpaceModuleCatalog.IsKnown(moduleKey))
        {
            return false;
        }

        var stored = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => setting.SpaceId == membership.SpaceId && setting.Key == moduleKey)
            .Select(setting => (bool?)setting.Enabled)
            .FirstOrDefaultAsync(cancellationToken);
        return stored ?? SpaceModuleCatalog.IsEnabledByDefault(membership.Type, moduleKey);
    }
}

public static class SpaceProblems
{
    public static IResult Problem(int status, string code, string detail) =>
        Results.Problem(detail, statusCode: status, title: code, extensions: new Dictionary<string, object?> { ["code"] = code });

    public static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "not_found", "Not found.");

    public static IResult Forbidden() => Problem(StatusCodes.Status403Forbidden, "forbidden", "You do not have permission to do this.");

    public static IResult Archived() => Problem(StatusCodes.Status409Conflict, "space_archived", "This space is archived and read-only.");

    public static IResult ModuleDisabled() => Problem(StatusCodes.Status404NotFound, "module_disabled", "This module is not enabled for this space.");
}

public sealed class SpaceAccessFilter(SpaceRole minimumRole, string? requiredModule) : IEndpointFilter
{
    public const string MembershipItemKey = "framily.space-membership";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var userIdText = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdText, out var userId))
        {
            return Results.Unauthorized();
        }

        if (!Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var spaceId))
        {
            return SpaceProblems.NotFound();
        }

        var access = http.RequestServices.GetRequiredService<ISpaceAccess>();
        var membership = await access.GetMembershipAsync(spaceId, userId, http.RequestAborted);
        if (membership is null)
        {
            return SpaceProblems.NotFound();
        }

        if (membership.Role < minimumRole)
        {
            return SpaceProblems.Forbidden();
        }

        if (requiredModule is not null && !await access.IsModuleEnabledAsync(membership, requiredModule, http.RequestAborted))
        {
            return SpaceProblems.ModuleDisabled();
        }

        if (membership.Archived
            && !HttpMethods.IsGet(http.Request.Method)
            && !HttpMethods.IsHead(http.Request.Method)
            && http.GetEndpoint()?.Metadata.GetMetadata<AllowWhenArchivedMetadata>() is null)
        {
            return SpaceProblems.Archived();
        }

        http.Items[MembershipItemKey] = membership;
        return await next(context);
    }
}

public sealed class AllowWhenArchivedMetadata;

public sealed class CoupleSpaceOnlyFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.HttpContext.GetSpaceMembership().Type == SpaceType.Couple
            ? await next(context)
            : SpaceProblems.ModuleDisabled();
}

public static class SpaceAccessExtensions
{
    public static TBuilder AllowWhenArchived<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AllowWhenArchivedMetadata());

    public static TBuilder RequireSpaceRole<TBuilder>(this TBuilder builder, SpaceRole minimumRole)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(new SpaceAccessFilter(minimumRole, null));

    public static TBuilder RequireSpaceModule<TBuilder>(this TBuilder builder, string moduleKey, SpaceRole minimumRole = SpaceRole.Member)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(new SpaceAccessFilter(minimumRole, moduleKey));

    public static SpaceMembership GetSpaceMembership(this HttpContext http) =>
        (SpaceMembership)(http.Items[SpaceAccessFilter.MembershipItemKey]
            ?? throw new InvalidOperationException("Endpoint is not protected by a space access filter."));
}
