using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Trips;

public sealed record PackingListRequest(string? Title);

public sealed record PackingTemplateRequest(string? Template, string? Title);

public static class PackingEndpoints
{
    public static void Map(RouteGroupBuilder space)
    {
        space.MapGet("/trips/{tripId:guid}/packing", ListAsync);
        space.MapPost("/trips/{tripId:guid}/packing", CreateAsync);
        space.MapPost("/trips/{tripId:guid}/packing/from-template", FromTemplateAsync);
    }

    private static async Task<IResult> ListAsync(Guid id, Guid tripId, HttpContext http, FramilyDbContext db, ListViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (!await TripEndpoints.ActiveTrips(db, id).AnyAsync(trip => trip.Id == tripId, ct))
        {
            return SpaceProblems.NotFound();
        }

        var lists = await db.Lists
            .AsNoTracking()
            .Where(list => list.SpaceId == id && list.TripId == tripId && list.Kind == ListKind.Packing && list.DeletedAt == null && list.ArchivedAt == null)
            .OrderBy(list => list.CreatedAt)
            .ThenBy(list => list.Id)
            .ToListAsync(ct);
        var details = new List<ListView>(lists.Count);
        foreach (var list in lists)
        {
            details.Add(await views.DetailAsync(list, membership, ct));
        }

        return Results.Ok(new CursorPage<ListView>(details, null));
    }

    private static async Task<(SharedList? List, IResult? Failure)> NewListAsync(
        Guid spaceId, Guid tripId, string title, IEnumerable<string>? items, SpaceMembership membership,
        FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await TripInput.LockSpaceAsync(db, spaceId, ct);
        if (await db.Lists.CountAsync(list => list.SpaceId == spaceId && list.DeletedAt == null, ct) >= ListRules.MaxListsPerSpace)
        {
            return (null, TripInput.LimitReached($"A space can have at most {ListRules.MaxListsPerSpace} lists."));
        }

        var now = clock.GetUtcNow();
        var list = new SharedList
        {
            Id = Guid.NewGuid(),
            SpaceId = spaceId,
            TripId = tripId,
            CreatedById = membership.UserId,
            Title = title,
            Kind = ListKind.Packing,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Lists.Add(list);
        var position = 0;
        foreach (var text in items ?? [])
        {
            db.ListItems.Add(new SharedListItem
            {
                Id = Guid.NewGuid(),
                ListId = list.Id,
                Text = text,
                Position = position++,
                CreatedById = membership.UserId,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (list, null);
    }

    private static async Task<IResult> CreateAsync(
        Guid id, Guid tripId, PackingListRequest request, HttpContext http, FramilyDbContext db, ListViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, await TripEndpoints.IsParticipantAsync(db, tripId, membership.UserId, ct), membership))
        {
            return SpaceProblems.Forbidden();
        }

        var failure = new ValidationFailure();
        var title = request.Title?.Trim();
        TripInput.CheckText(failure, "title", title, 1, ListRules.MaxTitleLength, "The title");
        if (failure.Any)
        {
            return failure.ToResult();
        }

        var (list, problem) = await NewListAsync(id, tripId, title!, null, membership, db, clock, ct);
        if (list is null)
        {
            return problem!;
        }

        await TripInput.AuditAsync(audit, "list.created", membership.UserId, id, "List", list.Id, new { list.Title, Kind = list.Kind.ToString(), TripId = tripId }, ct);
        return Results.Created($"/api/spaces/{id}/lists/{list.Id}", await views.DetailAsync(list, membership, ct));
    }

    private static async Task<IResult> FromTemplateAsync(
        Guid id, Guid tripId, PackingTemplateRequest request, HttpContext http, FramilyDbContext db, ListViews views, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var trip = await TripEndpoints.ActiveTrips(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == tripId, ct);
        if (trip is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!TripAccess.CanEdit(trip, await TripEndpoints.IsParticipantAsync(db, tripId, membership.UserId, ct), membership))
        {
            return SpaceProblems.Forbidden();
        }

        var failure = new ValidationFailure();
        var template = PackingTemplates.Find(request.Template);
        if (template is null)
        {
            failure.Add("template", "The template must be beach, city, camping, winter or festival.");
        }

        var locale = await db.Users.AsNoTracking().Where(user => user.Id == membership.UserId).Select(user => user.Locale).FirstOrDefaultAsync(ct) ?? "en";
        var title = InputText.Clean(request.Title);
        if (title is not null)
        {
            TripInput.CheckText(failure, "title", title, 1, ListRules.MaxTitleLength, "The title");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        var (list, problem) = await NewListAsync(id, tripId, title ?? template!.Title(locale), template!.ItemTexts(locale), membership, db, clock, ct);
        if (list is null)
        {
            return problem!;
        }

        await TripInput.AuditAsync(audit, "list.created", membership.UserId, id, "List", list.Id, new { list.Title, Kind = list.Kind.ToString(), TripId = tripId, Template = template.Key }, ct);
        return Results.Created($"/api/spaces/{id}/lists/{list.Id}", await views.DetailAsync(list, membership, ct));
    }
}
