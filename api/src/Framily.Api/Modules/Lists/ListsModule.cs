using System.Text.Json;
using Framily.Api.Modules.Expenses;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Lists;

public sealed class ListsModule : FramilyModule
{
    public override string Name => "Lists";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemberAuthors>();
        services.AddScoped<ListViews>();
        services.AddScoped<Shared.Spaces.ISpaceMemberRemovalHook, ListsMemberRemoval>();
        services.AddScoped<Accounts.IPersonalDataSource, ListsPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var lists = app.MapGroup("/api/spaces/{id:guid}/lists").RequireAuthorization();
        lists.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, ListRules.ModuleKey));

        lists.MapPost("", CreateAsync);
        lists.MapGet("", ListAsync);
        lists.MapGet("/{listId:guid}", GetAsync);
        lists.MapPut("/{listId:guid}", UpdateAsync);
        lists.MapPost("/{listId:guid}/archive", ArchiveAsync);
        lists.MapPost("/{listId:guid}/unarchive", UnarchiveAsync);
        lists.MapDelete("/{listId:guid}", DeleteAsync);
        lists.MapPost("/{listId:guid}/items", AddItemAsync);
        lists.MapPut("/{listId:guid}/items/{itemId:guid}", UpdateItemAsync);
        lists.MapDelete("/{listId:guid}/items/{itemId:guid}", DeleteItemAsync);
        lists.MapPut("/{listId:guid}/items/{itemId:guid}/done", SetDoneAsync);
        lists.MapPost("/{listId:guid}/items/reorder", ReorderAsync);
        lists.MapPut("/{listId:guid}/items/{itemId:guid}/reserve", ReserveAsync);
        lists.MapDelete("/{listId:guid}/items/{itemId:guid}/reserve", UnreserveAsync);
    }

    private sealed record ParsedItem(
        string Text, string? Note, string? Url, long? PriceCents, string? Currency, Guid? AssigneeId, DateOnly? DueDate);

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(
        IAuditLog audit, string action, Guid actor, Guid spaceId, string targetType, Guid targetId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: targetType, TargetId: targetId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static IQueryable<SharedList> ActiveLists(FramilyDbContext db, Guid spaceId) =>
        db.Lists.Where(list => list.SpaceId == spaceId && list.DeletedAt == null);

    private static bool TryEnum<T>(string? text, out T value) where T : struct, Enum =>
        Enum.TryParse(text, true, out value) && Enum.IsDefined(value) && !int.TryParse(text, out _);

    private static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private static void CheckText(ValidationFailure failure, string field, string? text, int min, int max, string label)
    {
        if (text is null || text.Length < min || text.Length > max)
        {
            failure.Add(field, min == 0 ? $"{label} must be at most {max} characters." : $"{label} must be {min} to {max} characters.");
        }
        else if (!InputText.IsStorable(text))
        {
            failure.Add(field, $"{label} contains characters that cannot be stored.");
        }
    }

    private static bool IsSafeUrl(string url) =>
        url.Length <= ListRules.MaxUrlLength
        && !url.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && uri.Host.Length > 0;

    private static async Task<(ParsedItem? Value, ValidationFailure Failure)> ParseItemAsync(
        ListItemRequest request, SharedList list, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var failure = new ValidationFailure();

        var text = request.Text?.Trim();
        CheckText(failure, "text", text, 1, ListRules.MaxItemTextLength, "The text");
        var note = InputText.Clean(request.Note);
        if (note is not null)
        {
            CheckText(failure, "note", note, 0, ListRules.MaxNoteLength, "The note");
        }

        var url = InputText.Clean(request.Url);
        if (url is not null && !IsSafeUrl(url))
        {
            failure.Add("url", "The link must be a valid https address of at most 500 characters.");
        }

        if (request.PriceCents is < 0 or > ListRules.MaxPriceCents)
        {
            failure.Add("priceCents", "The price must be zero or more and not unreasonably large.");
        }

        var currency = InputText.Clean(request.Currency)?.ToUpperInvariant();
        if (currency is not null && !ExpenseCurrencies.TryGetExponent(currency, out _))
        {
            failure.Add("currency", "The currency is not supported.");
        }

        DateOnly? dueDate = null;
        if (request.DueDate is not null)
        {
            if (!InputText.TryParseDate(request.DueDate, out var parsedDate))
            {
                failure.Add("dueDate", "The due date must be formatted as YYYY-MM-DD.");
            }
            else if (parsedDate < ListRules.EarliestDate || parsedDate > Today(clock).AddYears(ListRules.MaxYearsAhead))
            {
                failure.Add("dueDate", "The due date must be after 1999 and not too far ahead.");
            }
            else
            {
                dueDate = parsedDate;
            }
        }

        if (request.AssigneeUserId is { } assignee)
        {
            if (ListAccess.IsWishlist(list))
            {
                failure.Add("assigneeUserId", "Items on a wishlist cannot be assigned.");
            }
            else if (!await db.SpaceMembers.AnyAsync(member => member.SpaceId == list.SpaceId && member.UserId == assignee, ct))
            {
                failure.Add("assigneeUserId", "The assignee must be a member of this space.");
            }
        }

        if (failure.Any)
        {
            return (null, failure);
        }

        var price = request.PriceCents;
        return (new ParsedItem(text!, note, url, price, price is null ? null : currency ?? ListRules.DefaultCurrency, request.AssigneeUserId, dueDate), failure);
    }

    private static async Task NotifySafelyAsync(Func<Task> notify, ILogger logger)
    {
        try
        {
            await notify();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not send list notifications");
        }
    }

    private static Task NotifyAssigneeAsync(
        FramilyDbContext db, INotifier notifier, SharedList list, SharedListItem item, Guid actor, ILogger logger, CancellationToken ct)
    {
        if (item.AssigneeId is not { } assignee || assignee == actor)
        {
            return Task.CompletedTask;
        }

        return NotifySafelyAsync(async () =>
        {
            var spaceName = await db.Spaces.Where(space => space.Id == list.SpaceId).Select(space => space.Name).FirstAsync(ct);
            var by = await db.Users.Where(user => user.Id == actor).Select(user => user.DisplayName).FirstAsync(ct);
            await notifier.NotifyAsync(
                [assignee],
                ListRules.Types.ItemAssigned,
                new ListNotificationPayload(list.SpaceId, spaceName, list.Id, list.Title, item.Text, by),
                list.SpaceId,
                ct);
        }, logger);
    }

    private static Task LockListAsync(FramilyDbContext db, Guid listId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM lists WHERE \"Id\" = {listId} FOR UPDATE", ct);

    private static IResult Archived() =>
        SpaceProblems.Problem(StatusCodes.Status409Conflict, "list_archived", "This list is archived.");

    private static IResult LimitReached(string detail) =>
        SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", detail);

    private static async Task<IResult> CreateAsync(
        Guid id, ListRequest request, HttpContext http, FramilyDbContext db, ListViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var failure = new ValidationFailure();
        var title = request.Title?.Trim();
        CheckText(failure, "title", title, 1, ListRules.MaxTitleLength, "The title");
        var description = InputText.Clean(request.Description);
        if (description is not null)
        {
            CheckText(failure, "description", description, 0, ListRules.MaxDescriptionLength, "The description");
        }

        if (!TryEnum(request.Kind, out ListKind kind))
        {
            failure.Add("kind", "The kind must be Checklist, BucketList, Wishlist, Shopping, Packing or Custom.");
        }

        Guid? wishlistOwner = null;
        if (!failure.Errors.ContainsKey("kind"))
        {
            if (kind == ListKind.Wishlist)
            {
                wishlistOwner = request.WishlistOwnerUserId ?? membership.UserId;
            }
            else if (request.WishlistOwnerUserId is not null)
            {
                failure.Add("wishlistOwnerUserId", "Only a wishlist has an owner.");
            }
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        if (wishlistOwner is { } owner && owner != membership.UserId)
        {
            if (membership.Role < SpaceRole.Admin)
            {
                return SpaceProblems.Forbidden();
            }

            if (!await db.SpaceMembers.AnyAsync(member => member.SpaceId == id && member.UserId == owner, ct))
            {
                return ValidationFailure.Single("wishlistOwnerUserId", "The wishlist owner must be a member of this space.");
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM spaces WHERE \"Id\" = {id} FOR UPDATE", ct);
        if (await ActiveLists(db, id).CountAsync(ct) >= ListRules.MaxListsPerSpace)
        {
            return LimitReached($"A space can have at most {ListRules.MaxListsPerSpace} lists.");
        }

        var now = clock.GetUtcNow();
        var list = new SharedList
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            WishlistOwnerId = wishlistOwner,
            Title = title!,
            Description = description,
            Kind = kind,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Lists.Add(list);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await AuditAsync(audit, "list.created", membership.UserId, id, "List", list.Id, new { list.Title, Kind = list.Kind.ToString() }, ct);
        return Results.Created($"/api/spaces/{id}/lists/{list.Id}", await views.ListAsync(list, membership, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid id, string? kind, bool? archived, string? cursor, int? limit, HttpContext http, FramilyDbContext db, ListViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var query = ActiveLists(db, id).AsNoTracking();
        if (kind is not null)
        {
            if (!TryEnum(kind, out ListKind parsedKind))
            {
                return ValidationFailure.Single("kind", "The kind is not valid.");
            }

            query = query.Where(list => list.Kind == parsedKind);
        }

        query = archived == true ? query.Where(list => list.ArchivedAt != null) : query.Where(list => list.ArchivedAt == null);

        if (cursor is not null)
        {
            if (!ListCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = query.Where(list => list.CreatedAt < createdAt || (list.CreatedAt == createdAt && list.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var rows = await query
            .OrderByDescending(list => list.CreatedAt)
            .ThenByDescending(list => list.Id)
            .Take(take + 1)
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? ListCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new CursorPage<ListView>(await views.ListsAsync(page, membership, ct), next));
    }

    private static async Task<IResult> GetAsync(Guid id, Guid listId, HttpContext http, FramilyDbContext db, ListViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).AsNoTracking().FirstOrDefaultAsync(item => item.Id == listId, ct);
        return list is null ? SpaceProblems.NotFound() : Results.Ok(await views.DetailAsync(list, membership, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid listId, ListUpdateRequest request, HttpContext http, FramilyDbContext db, ListViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(item => item.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.CanManageList(list, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var failure = new ValidationFailure();
        var title = request.Title?.Trim();
        CheckText(failure, "title", title, 1, ListRules.MaxTitleLength, "The title");
        var description = InputText.Clean(request.Description);
        if (description is not null)
        {
            CheckText(failure, "description", description, 0, ListRules.MaxDescriptionLength, "The description");
        }

        if (failure.Any)
        {
            return failure.ToResult();
        }

        list.Title = title!;
        list.Description = description;
        list.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "list.updated", membership.UserId, id, "List", list.Id, new { list.Title }, ct);
        return Results.Ok(await views.ListAsync(list, membership, ct));
    }

    private static async Task<IResult> SetArchivedAsync(
        Guid id, Guid listId, bool archive, HttpContext http, FramilyDbContext db, ListViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(item => item.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.CanManageList(list, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if ((list.ArchivedAt is not null) != archive)
        {
            var now = clock.GetUtcNow();
            list.ArchivedAt = archive ? now : null;
            list.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            await AuditAsync(audit, archive ? "list.archived" : "list.updated", membership.UserId, id, "List", list.Id,
                new { list.Title, Archived = archive }, ct);
        }

        return Results.Ok(await views.ListAsync(list, membership, ct));
    }

    private static Task<IResult> ArchiveAsync(
        Guid id, Guid listId, HttpContext http, FramilyDbContext db, ListViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct) =>
        SetArchivedAsync(id, listId, true, http, db, views, audit, clock, ct);

    private static Task<IResult> UnarchiveAsync(
        Guid id, Guid listId, HttpContext http, FramilyDbContext db, ListViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct) =>
        SetArchivedAsync(id, listId, false, http, db, views, audit, clock, ct);

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid listId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(item => item.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.CanManageList(list, membership))
        {
            return SpaceProblems.Forbidden();
        }

        list.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "list.deleted", membership.UserId, id, "List", list.Id, new { list.Title }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AddItemAsync(
        Guid id, Guid listId, ListItemRequest request, HttpContext http, FramilyDbContext db, ListViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<ListsModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockListAsync(db, listId, ct);
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(item => item.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        var (parsed, failure) = await ParseItemAsync(request, list, db, clock, ct);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        var existing = await db.ListItems.Where(item => item.ListId == listId).Select(item => item.Position).ToListAsync(ct);
        if (existing.Count >= ListRules.MaxItemsPerList)
        {
            return LimitReached($"A list can have at most {ListRules.MaxItemsPerList} items.");
        }

        var now = clock.GetUtcNow();
        var item = new SharedListItem
        {
            Id = Guid.NewGuid(),
            ListId = listId,
            Text = parsed.Text,
            Note = parsed.Note,
            Url = parsed.Url,
            PriceCents = parsed.PriceCents,
            Currency = parsed.Currency,
            Position = existing.Count == 0 ? 0 : existing.Max() + 1,
            AssigneeId = parsed.AssigneeId,
            DueDate = parsed.DueDate,
            CreatedById = membership.UserId,
            CreatedAt = now,
        };
        db.ListItems.Add(item);
        list.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await AuditAsync(audit, "list.item.created", membership.UserId, id, "ListItem", item.Id, new { ListId = listId, item.Text }, ct);
        await NotifyAssigneeAsync(db, notifier, list, item, membership.UserId, logger, ct);
        return Results.Created($"/api/spaces/{id}/lists/{listId}", await views.ItemAsync(list, item, membership, ct));
    }

    private static async Task<IResult> UpdateItemAsync(
        Guid id, Guid listId, Guid itemId, ListItemRequest request, HttpContext http, FramilyDbContext db, ListViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<ListsModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(entry => entry.Id == listId, ct);
        var item = list is null ? null : await db.ListItems.FirstOrDefaultAsync(entry => entry.Id == itemId && entry.ListId == listId, ct);
        if (list is null || item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.CanManageItem(list, item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = await ParseItemAsync(request, list, db, clock, ct);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        var assigneeChanged = parsed.AssigneeId != item.AssigneeId;
        item.Text = parsed.Text;
        item.Note = parsed.Note;
        item.Url = parsed.Url;
        item.PriceCents = parsed.PriceCents;
        item.Currency = parsed.Currency;
        item.AssigneeId = parsed.AssigneeId;
        item.DueDate = parsed.DueDate;
        list.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);

        await AuditAsync(audit, "list.item.updated", membership.UserId, id, "ListItem", item.Id, new { ListId = listId, item.Text }, ct);
        if (assigneeChanged)
        {
            await NotifyAssigneeAsync(db, notifier, list, item, membership.UserId, logger, ct);
        }

        return Results.Ok(await views.ItemAsync(list, item, membership, ct));
    }

    private static async Task<IResult> DeleteItemAsync(
        Guid id, Guid listId, Guid itemId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(entry => entry.Id == listId, ct);
        var item = list is null ? null : await db.ListItems.FirstOrDefaultAsync(entry => entry.Id == itemId && entry.ListId == listId, ct);
        if (list is null || item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.CanManageItem(list, item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        db.ListItems.Remove(item);
        list.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await AuditAsync(audit, "list.item.deleted", membership.UserId, id, "ListItem", item.Id, new { ListId = listId, item.Text }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetDoneAsync(
        Guid id, Guid listId, Guid itemId, ListItemDoneRequest request, HttpContext http, FramilyDbContext db, ListViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(entry => entry.Id == listId, ct);
        var item = list is null ? null : await db.ListItems.FirstOrDefaultAsync(entry => entry.Id == itemId && entry.ListId == listId, ct);
        if (list is null || item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (ListAccess.IsWishlist(list) && !ListAccess.IsWishlistOwner(list, membership.UserId))
        {
            return SpaceProblems.Forbidden();
        }

        if (request.Done is not { } done)
        {
            return ValidationFailure.Single("done", "Done must be true or false.");
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        if (item.Done != done)
        {
            var now = clock.GetUtcNow();
            item.Done = done;
            item.DoneAt = done ? now : null;
            item.DoneById = done ? membership.UserId : null;
            list.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            await AuditAsync(audit, "list.item.done", membership.UserId, id, "ListItem", item.Id, new { ListId = listId, item.Text, Done = done }, ct);
        }

        return Results.Ok(await views.ItemAsync(list, item, membership, ct));
    }

    private static async Task<IResult> ReorderAsync(
        Guid id, Guid listId, ListReorderRequest request, HttpContext http, FramilyDbContext db, ListViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var raw = request.ItemIds;
        if (raw is null || raw.Count > ListRules.MaxItemsPerList)
        {
            return ValidationFailure.Single("itemIds", "Send every item of the list, in the new order.");
        }

        var ordered = new List<Guid>();
        foreach (var text in raw)
        {
            if (!Guid.TryParse(text, out var itemId))
            {
                return ValidationFailure.Single("itemIds", "One of the items does not exist in this list.");
            }

            ordered.Add(itemId);
        }

        if (ordered.Distinct().Count() != ordered.Count)
        {
            return ValidationFailure.Single("itemIds", "Each item may appear only once.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockListAsync(db, listId, ct);
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(entry => entry.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        var items = await db.ListItems.Where(item => item.ListId == listId).ToListAsync(ct);
        if (items.Count != ordered.Count || !items.Select(item => item.Id).ToHashSet().SetEquals(ordered))
        {
            return ValidationFailure.Single("itemIds", "The order must contain every item of the list exactly once.", "invalid_order");
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        var byId = items.ToDictionary(item => item.Id);
        for (var position = 0; position < ordered.Count; position++)
        {
            byId[ordered[position]].Position = position;
        }

        list.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(await views.DetailAsync(list, membership, ct));
    }

    private static IResult NotAWishlist() =>
        SpaceProblems.Problem(StatusCodes.Status409Conflict, "not_a_wishlist", "Only items on a wishlist can be reserved.");

    private static async Task<IResult> ReserveAsync(
        Guid id, Guid listId, Guid itemId, HttpContext http, FramilyDbContext db, ListViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockListAsync(db, listId, ct);
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(entry => entry.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.IsWishlist(list))
        {
            return NotAWishlist();
        }

        if (ListAccess.IsWishlistOwner(list, membership.UserId))
        {
            return SpaceProblems.Forbidden();
        }

        var item = await db.ListItems.FirstOrDefaultAsync(entry => entry.Id == itemId && entry.ListId == listId, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        var holder = await db.ListReservations.Where(reservation => reservation.ItemId == itemId).Select(reservation => (Guid?)reservation.UserId).FirstOrDefaultAsync(ct);
        if (holder is null)
        {
            db.ListReservations.Add(new ItemReservation { ItemId = itemId, UserId = membership.UserId, CreatedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        else if (holder != membership.UserId)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "already_reserved", "Someone else already reserved this gift.");
        }

        return Results.Ok(await views.ItemAsync(list, item, membership, ct));
    }

    private static async Task<IResult> UnreserveAsync(
        Guid id, Guid listId, Guid itemId, HttpContext http, FramilyDbContext db, ListViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var list = await ActiveLists(db, id).FirstOrDefaultAsync(entry => entry.Id == listId, ct);
        if (list is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!ListAccess.IsWishlist(list))
        {
            return NotAWishlist();
        }

        if (ListAccess.IsWishlistOwner(list, membership.UserId))
        {
            return SpaceProblems.Forbidden();
        }

        var item = await db.ListItems.FirstOrDefaultAsync(entry => entry.Id == itemId && entry.ListId == listId, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (list.ArchivedAt is not null)
        {
            return Archived();
        }

        var reservation = await db.ListReservations.FirstOrDefaultAsync(entry => entry.ItemId == itemId, ct);
        if (reservation is not null)
        {
            if (reservation.UserId != membership.UserId && membership.Role < SpaceRole.Admin)
            {
                return SpaceProblems.Forbidden();
            }

            db.ListReservations.Remove(reservation);
            await db.SaveChangesAsync(ct);
        }

        return Results.Ok(await views.ItemAsync(list, item, membership, ct));
    }
}
