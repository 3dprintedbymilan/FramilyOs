using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Framily.Api.Modules.Feed;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Events;

public sealed record EventNotificationPayload(
    Guid EventId,
    string Title,
    DateTimeOffset StartsAt,
    string TimeZone,
    string SpaceName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HoursBefore = null);

public sealed class EventsModule : FramilyModule
{
    public override string Name => "Events";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<EventViews>();
        services.AddScoped<EventReminderService>();
        services.AddScoped<Shared.Spaces.ISpaceMemberRemovalHook, EventsMemberRemoval>();
        services.AddScoped<Accounts.IPersonalDataSource, EventsPersonalData>();
    }

    public override void MapEndpoints(RouteGroupBuilder routes)
    {
        routes.MapGet("/upcoming", ListUpcomingAsync).RequireAuthorization();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var events = app.MapGroup("/api/spaces/{id:guid}/events").RequireAuthorization();
        events.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, EventRules.ModuleKey));

        events.MapPost("", CreateAsync);
        events.MapGet("", ListAsync);
        events.MapGet("/{eventId:guid}", GetAsync);
        events.MapPut("/{eventId:guid}", UpdateAsync);
        events.MapDelete("/{eventId:guid}", DeleteAsync);
        events.MapPut("/{eventId:guid}/rsvp", SetRsvpAsync);
        events.MapDelete("/{eventId:guid}/rsvp", RemoveRsvpAsync);
        events.MapGet("/{eventId:guid}/attendees", ListAttendeesAsync);
        events.MapDelete("/{eventId:guid}/attendees/{userId:guid}", RemoveAttendeeAsync);
        events.MapPost("/{eventId:guid}/attendees/{userId:guid}/restore", RestoreAttendeeAsync);
        events.MapGet("/{eventId:guid}/exclusions", ListExclusionsAsync);
    }

    private sealed record Parsed(string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, string TimeZone, bool AllDay, string? Location, int? Capacity);

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);

    private static Task AuditAsync(IAuditLog audit, string action, Guid actor, Guid spaceId, Guid eventId, object? details, CancellationToken ct) =>
        audit.RecordAsync(
            new AuditRecord(action, ActorUserId: actor, SpaceId: spaceId, TargetType: "Event", TargetId: eventId.ToString(), DetailsJson: details is null ? null : Json(details)),
            ct);

    private static string KeyPrefix(Guid spaceId, Guid userId) => $"spaces/{spaceId}/{userId}/";

    private static Guid CurrentUserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static (Parsed? Value, Dictionary<string, string[]> Errors) Parse(EventRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var title = request.Title?.Trim() ?? "";
        if (title.Length is < 1 or > EventRules.MaxTitleLength)
        {
            errors["title"] = [$"Title must be 1 to {EventRules.MaxTitleLength} characters."];
        }

        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (description?.Length > EventRules.MaxDescriptionLength)
        {
            errors["description"] = [$"Description must be at most {EventRules.MaxDescriptionLength} characters."];
        }

        var location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
        if (location?.Length > EventRules.MaxLocationLength)
        {
            errors["location"] = [$"Location must be at most {EventRules.MaxLocationLength} characters."];
        }

        if (request.Capacity is < 1 or > EventRules.MaxCapacity)
        {
            errors["capacity"] = [$"Capacity must be between 1 and {EventRules.MaxCapacity}."];
        }

        if (!EventTimeZones.IsValid(request.TimeZone))
        {
            errors["timeZone"] = ["Choose a valid IANA time zone, for example Europe/Brussels."];
        }

        if (request.StartsAt is null)
        {
            errors["startsAt"] = ["A start time is required."];
        }
        else if (request.EndsAt is { } end && end.ToUniversalTime() <= request.StartsAt.Value.ToUniversalTime())
        {
            errors["endsAt"] = ["The end must be after the start."];
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        return (new Parsed(
            title,
            description,
            request.StartsAt!.Value.ToUniversalTime(),
            request.EndsAt?.ToUniversalTime(),
            request.TimeZone!,
            request.AllDay ?? false,
            location,
            request.Capacity), errors);
    }

    private static async Task<string?> CoverErrorAsync(
        Guid spaceId, Guid userId, string key, Guid? exceptEventId, FramilyDbContext db, IMediaStorage storage, CancellationToken ct)
    {
        var prefix = KeyPrefix(spaceId, userId);
        if (!key.StartsWith(prefix, StringComparison.Ordinal) || !EventRules.KeyIdPattern().IsMatch(key[prefix.Length..]))
        {
            return "The cover image key is not valid.";
        }

        if (!await storage.ExistsAsync(key, ct))
        {
            return "The cover image was not uploaded.";
        }

        if (await db.Events.AnyAsync(item => item.CoverImageKey == key && item.Id != exceptEventId, ct)
            || await db.PostImages.AnyAsync(image => image.Key == key, ct)
            || await db.MediaItems.AnyAsync(media => media.Key == key || media.ThumbnailKey == key, ct))
        {
            return "The cover image is already in use.";
        }

        return null;
    }

    internal static IQueryable<Event> VisibleEvents(FramilyDbContext db, Guid viewerId) =>
        db.Events.Where(item => item.DeletedAt == null
            && !db.EventExclusions.Any(exclusion => exclusion.EventId == item.Id && exclusion.UserId == viewerId));

    private static Task<Event?> FindVisibleAsync(FramilyDbContext db, Guid spaceId, Guid eventId, Guid viewerId, bool track, CancellationToken ct)
    {
        var query = VisibleEvents(db, viewerId).Where(item => item.Id == eventId && item.SpaceId == spaceId);
        return (track ? query : query.AsNoTracking()).FirstOrDefaultAsync(ct);
    }

    private static bool CanManage(Event item, SpaceMembership membership) =>
        item.CreatedById == membership.UserId || membership.Role >= SpaceRole.Admin;

    private static Task<List<Guid>> GoingOrMaybeAsync(FramilyDbContext db, Guid eventId, Guid? except, CancellationToken ct) =>
        db.EventRsvps
            .AsNoTracking()
            .Where(rsvp => rsvp.EventId == eventId && rsvp.Status != RsvpStatus.Declined && rsvp.UserId != except)
            .Select(rsvp => rsvp.UserId)
            .ToListAsync(ct);

    private static async Task<IResult> CreateAsync(
        Guid id, EventRequest request, HttpContext http, FramilyDbContext db, IMediaStorage storage, EventViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, errors) = Parse(request);
        var now = clock.GetUtcNow();
        if (parsed is not null && parsed.StartsAt < now - EventRules.MaxPastStart)
        {
            errors["startsAt"] = ["The start may not be more than a day in the past."];
            parsed = null;
        }

        if (parsed is null)
        {
            return Results.ValidationProblem(errors);
        }

        if (request.CoverImageKey is not null)
        {
            var coverError = await CoverErrorAsync(id, membership.UserId, request.CoverImageKey, null, db, storage, ct);
            if (coverError is not null)
            {
                return Invalid("coverImageKey", coverError);
            }
        }

        var item = new Event
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Title = parsed.Title,
            Description = parsed.Description,
            StartsAt = parsed.StartsAt,
            EndsAt = parsed.EndsAt,
            TimeZone = parsed.TimeZone,
            AllDay = parsed.AllDay,
            Location = parsed.Location,
            Capacity = parsed.Capacity,
            CoverImageKey = request.CoverImageKey,
            RsvpClosed = request.RsvpClosed ?? false,
            CreatedAt = now,
        };
        db.Events.Add(item);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (request.CoverImageKey is not null)
        {
            return Invalid("coverImageKey", "The cover image is already in use.");
        }

        await AuditAsync(audit, "event.created", membership.UserId, id, item.Id, new { item.Title, item.StartsAt }, ct);

        var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
        var invitees = await db.SpaceMembers.Where(member => member.SpaceId == id && member.UserId != membership.UserId).Select(member => member.UserId).ToListAsync(ct);
        await notifier.NotifyAsync(invitees, EventRules.Types.Invited, new EventNotificationPayload(item.Id, item.Title, item.StartsAt, item.TimeZone, spaceName), id, ct);

        return Results.Created($"/api/spaces/{id}/events/{item.Id}", await views.EventAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> ListAsync(
        Guid id, DateTimeOffset? from, DateTimeOffset? to, string? cursor, int? limit, string? order,
        HttpContext http, FramilyDbContext db, EventViews views, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var roles = new Dictionary<Guid, SpaceRole> { [id] = membership.Role };
        var descending = false;
        if (order is not null)
        {
            if (string.Equals(order, "desc", StringComparison.OrdinalIgnoreCase))
            {
                descending = true;
            }
            else if (!string.Equals(order, "asc", StringComparison.OrdinalIgnoreCase))
            {
                return Invalid("order", "Order must be asc or desc.");
            }
        }

        var query = VisibleEvents(db, membership.UserId).AsNoTracking().Where(item => item.SpaceId == id);
        var fromUtc = from?.ToUniversalTime();
        var toUtc = to?.ToUniversalTime();

        if (fromUtc is { } rangeStart && toUtc is { } rangeEnd)
        {
            if (rangeEnd <= rangeStart || (rangeEnd - rangeStart).TotalDays > EventRules.MaxRangeDays)
            {
                return Invalid("to", $"The range must be positive and at most {EventRules.MaxRangeDays} days.");
            }

            query = query.Where(item => item.StartsAt < rangeEnd && (item.EndsAt ?? item.StartsAt) >= rangeStart);
            var ordered = descending
                ? query.OrderByDescending(item => item.StartsAt).ThenByDescending(item => item.Id)
                : query.OrderBy(item => item.StartsAt).ThenBy(item => item.Id);
            var all = await ordered.Take(EventRules.MaxRangeItems).ToListAsync(ct);
            return Results.Ok(new EventPage(await views.EventsAsync(all, membership.UserId, roles, ct), null));
        }

        var now = clock.GetUtcNow();
        if (descending)
        {
            var upper = toUtc ?? now;
            query = query.Where(item => (item.EndsAt ?? item.StartsAt) < upper);
            if (fromUtc is { } lowerBound)
            {
                query = query.Where(item => (item.EndsAt ?? item.StartsAt) >= lowerBound);
            }
        }
        else
        {
            var lower = fromUtc ?? now;
            query = query.Where(item => (item.EndsAt ?? item.StartsAt) >= lower);
            if (toUtc is { } upperBound)
            {
                query = query.Where(item => item.StartsAt < upperBound);
            }
        }

        if (cursor is not null)
        {
            if (!FeedCursor.TryDecode(cursor, out var startsAt, out var lastId))
            {
                return Invalid("cursor", "The cursor is not valid.");
            }

            query = descending
                ? query.Where(item => item.StartsAt < startsAt || (item.StartsAt == startsAt && item.Id.CompareTo(lastId) < 0))
                : query.Where(item => item.StartsAt > startsAt || (item.StartsAt == startsAt && item.Id.CompareTo(lastId) > 0));
        }

        var take = Math.Clamp(limit ?? EventRules.DefaultPageSize, 1, EventRules.MaxPageSize);
        var rows = await (descending
                ? query.OrderByDescending(item => item.StartsAt).ThenByDescending(item => item.Id)
                : query.OrderBy(item => item.StartsAt).ThenBy(item => item.Id))
            .Take(take + 1)
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? FeedCursor.Encode(page[^1].StartsAt, page[^1].Id) : null;
        return Results.Ok(new EventPage(await views.EventsAsync(page, membership.UserId, roles, ct), next));
    }

    private static async Task<IResult> ListUpcomingAsync(
        int? limit, HttpContext http, FramilyDbContext db, EventViews views, TimeProvider clock, CancellationToken ct)
    {
        var userId = CurrentUserId(http);
        var mine = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId)
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => new { space.Id, space.Name, space.Type, member.Role })
            .ToListAsync(ct);
        var ids = mine.Select(row => row.Id).ToList();
        var overrides = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => setting.Key == EventRules.ModuleKey && ids.Contains(setting.SpaceId))
            .ToDictionaryAsync(setting => setting.SpaceId, setting => setting.Enabled, ct);
        var enabled = mine
            .Where(row => overrides.TryGetValue(row.Id, out var on) ? on : SpaceModuleCatalog.IsEnabledByDefault(row.Type, EventRules.ModuleKey))
            .ToList();
        var enabledIds = enabled.Select(row => row.Id).ToList();

        var now = clock.GetUtcNow();
        var rows = await VisibleEvents(db, userId)
            .AsNoTracking()
            .Where(item => enabledIds.Contains(item.SpaceId) && (item.EndsAt ?? item.StartsAt) >= now)
            .OrderBy(item => item.StartsAt)
            .ThenBy(item => item.Id)
            .Take(Math.Clamp(limit ?? EventRules.DefaultUpcomingSize, 1, EventRules.MaxUpcomingSize))
            .ToListAsync(ct);
        var names = enabled.ToDictionary(row => row.Id, row => row.Name);
        var roles = enabled.ToDictionary(row => row.Id, row => row.Role);
        var items = await views.EventsAsync(rows, userId, roles, ct);
        return Results.Ok(items.Select(view => new UpcomingItem(view, names[view.SpaceId])).ToList());
    }

    private static async Task<IResult> GetAsync(Guid id, Guid eventId, HttpContext http, FramilyDbContext db, EventViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct);
        return item is null ? SpaceProblems.NotFound() : Results.Ok(await views.EventAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, Guid eventId, EventRequest request, HttpContext http, FramilyDbContext db, IMediaStorage storage, EventViews views,
        IAuditLog audit, INotifier notifier, TimeProvider clock, ILogger<EventsModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, true, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, errors) = Parse(request);
        var now = clock.GetUtcNow();
        if (parsed is not null && parsed.StartsAt != item.StartsAt && parsed.StartsAt < now - EventRules.MaxPastStart)
        {
            errors["startsAt"] = ["The start may not be more than a day in the past."];
            parsed = null;
        }

        if (parsed is null)
        {
            return Results.ValidationProblem(errors);
        }

        var previousKey = item.CoverImageKey;
        if (request.CoverImageKey is not null && request.CoverImageKey != previousKey)
        {
            var coverError = await CoverErrorAsync(id, membership.UserId, request.CoverImageKey, item.Id, db, storage, ct);
            if (coverError is not null)
            {
                return Invalid("coverImageKey", coverError);
            }
        }

        var startChanged = parsed.StartsAt != item.StartsAt;
        var locationChanged = !string.Equals(parsed.Location, item.Location, StringComparison.Ordinal);
        item.Title = parsed.Title;
        item.Description = parsed.Description;
        item.StartsAt = parsed.StartsAt;
        item.EndsAt = parsed.EndsAt;
        item.TimeZone = parsed.TimeZone;
        item.AllDay = parsed.AllDay;
        item.Location = parsed.Location;
        item.Capacity = parsed.Capacity;
        item.CoverImageKey = request.CoverImageKey;
        item.RsvpClosed = request.RsvpClosed ?? item.RsvpClosed;
        item.UpdatedAt = now;
        if (startChanged)
        {
            item.Reminder24hSentAt = null;
            item.Reminder1hSentAt = null;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (request.CoverImageKey is not null && request.CoverImageKey != previousKey)
        {
            return Invalid("coverImageKey", "The cover image is already in use.");
        }

        if (previousKey is not null && previousKey != item.CoverImageKey)
        {
            await DeleteObjectAsync(storage, previousKey, logger, ct);
        }

        await AuditAsync(audit, "event.updated", membership.UserId, id, item.Id, new { startChanged, locationChanged }, ct);
        if (startChanged || locationChanged)
        {
            var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
            var recipients = await GoingOrMaybeAsync(db, item.Id, membership.UserId, ct);
            await notifier.NotifyAsync(recipients, EventRules.Types.Updated, new EventNotificationPayload(item.Id, item.Title, item.StartsAt, item.TimeZone, spaceName), id, ct);
        }

        return Results.Ok(await views.EventAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task DeleteObjectAsync(IMediaStorage storage, string key, ILogger logger, CancellationToken ct)
    {
        try
        {
            await storage.DeleteAsync(key, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not delete cover image object {Key}", key);
        }
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, Guid eventId, HttpContext http, FramilyDbContext db, IMediaStorage storage, IAuditLog audit,
        INotifier notifier, TimeProvider clock, ILogger<EventsModule> logger, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, true, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var coverKey = item.CoverImageKey;
        var recipients = await GoingOrMaybeAsync(db, item.Id, membership.UserId, ct);
        item.DeletedAt = clock.GetUtcNow();
        item.CoverImageKey = null;
        await db.SaveChangesAsync(ct);
        if (coverKey is not null)
        {
            await DeleteObjectAsync(storage, coverKey, logger, ct);
        }

        await AuditAsync(audit, "event.deleted", membership.UserId, id, item.Id, new { byCreator = item.CreatedById == membership.UserId }, ct);
        var spaceName = await db.Spaces.Where(space => space.Id == id).Select(space => space.Name).FirstAsync(ct);
        await notifier.NotifyAsync(recipients, EventRules.Types.Cancelled, new EventNotificationPayload(item.Id, item.Title, item.StartsAt, item.TimeZone, spaceName), id, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetRsvpAsync(
        Guid id, Guid eventId, RsvpRequest request, HttpContext http, FramilyDbContext db, EventViews views, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (request.Status is null || int.TryParse(request.Status, out _) || !Enum.TryParse<RsvpStatus>(request.Status, true, out var status))
        {
            return Invalid("status", "Status must be Going, Maybe or Declined.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM events WHERE \"Id\" = {eventId} AND \"SpaceId\" = {id} FOR UPDATE", ct);
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (item.RsvpClosed)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "rsvp_closed", "RSVPs are closed for this event.");
        }

        var existing = await db.EventRsvps.FirstOrDefaultAsync(rsvp => rsvp.EventId == eventId && rsvp.UserId == membership.UserId, ct);
        if (status == RsvpStatus.Going && existing?.Status != RsvpStatus.Going && item.Capacity is { } capacity)
        {
            var going = await db.EventRsvps.CountAsync(rsvp => rsvp.EventId == eventId && rsvp.Status == RsvpStatus.Going, ct);
            if (going >= capacity)
            {
                return SpaceProblems.Problem(StatusCodes.Status409Conflict, "event_full", "This event is full.");
            }
        }

        var previous = existing?.Status.ToString();
        if (existing is null)
        {
            db.EventRsvps.Add(new EventRsvp { EventId = eventId, UserId = membership.UserId, Status = status, RespondedAt = clock.GetUtcNow() });
        }
        else
        {
            existing.Status = status;
            existing.RespondedAt = clock.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await AuditAsync(audit, "event.rsvp_changed", membership.UserId, id, eventId, new { status = status.ToString(), previous }, ct);
        return Results.Ok(await views.EventAsync(item, membership.UserId, membership.Role, ct));
    }

    private static async Task<IResult> RemoveRsvpAsync(
        Guid id, Guid eventId, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (item.RsvpClosed)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "rsvp_closed", "RSVPs are closed for this event.");
        }

        var removed = await db.EventRsvps.Where(rsvp => rsvp.EventId == eventId && rsvp.UserId == membership.UserId).ExecuteDeleteAsync(ct);
        if (removed > 0)
        {
            await AuditAsync(audit, "event.rsvp_changed", membership.UserId, id, eventId, new { status = (string?)null }, ct);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ListAttendeesAsync(
        Guid id, Guid eventId, HttpContext http, FramilyDbContext db, EventViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        if (await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct) is null)
        {
            return SpaceProblems.NotFound();
        }

        var rsvps = await db.EventRsvps.AsNoTracking().Where(rsvp => rsvp.EventId == eventId).ToListAsync(ct);
        var authors = await views.AuthorsAsync(rsvps.Select(rsvp => rsvp.UserId), ct);
        var result = rsvps
            .Where(rsvp => authors.ContainsKey(rsvp.UserId))
            .OrderBy(rsvp => rsvp.Status)
            .ThenBy(rsvp => rsvp.RespondedAt)
            .ThenBy(rsvp => rsvp.UserId)
            .Select(rsvp => new AttendeeView(authors[rsvp.UserId], rsvp.Status.ToString(), rsvp.RespondedAt))
            .ToList();
        return Results.Ok(result);
    }

    private static async Task<IResult> RemoveAttendeeAsync(
        Guid id, Guid eventId, Guid userId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        if (userId == item.CreatedById)
        {
            return Invalid("userId", "The organizer cannot be removed from their own event.");
        }

        if (!await db.SpaceMembers.AnyAsync(member => member.SpaceId == id && member.UserId == userId, ct))
        {
            return SpaceProblems.NotFound();
        }

        await db.EventRsvps.Where(rsvp => rsvp.EventId == eventId && rsvp.UserId == userId).ExecuteDeleteAsync(ct);
        if (!await db.EventExclusions.AnyAsync(exclusion => exclusion.EventId == eventId && exclusion.UserId == userId, ct))
        {
            db.EventExclusions.Add(new EventExclusion { EventId = eventId, UserId = userId, CreatedAt = clock.GetUtcNow() });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
            }
        }

        await AuditAsync(audit, "event.attendee_removed", membership.UserId, id, eventId, new { userId }, ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RestoreAttendeeAsync(
        Guid id, Guid eventId, Guid userId, HttpContext http, FramilyDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var restored = await db.EventExclusions.Where(exclusion => exclusion.EventId == eventId && exclusion.UserId == userId).ExecuteDeleteAsync(ct);
        if (restored > 0)
        {
            await AuditAsync(audit, "event.attendee_restored", membership.UserId, id, eventId, new { userId }, ct);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> ListExclusionsAsync(
        Guid id, Guid eventId, HttpContext http, FramilyDbContext db, EventViews views, CancellationToken ct)
    {
        var membership = http.GetSpaceMembership();
        var item = await FindVisibleAsync(db, id, eventId, membership.UserId, false, ct);
        if (item is null)
        {
            return SpaceProblems.NotFound();
        }

        if (!CanManage(item, membership))
        {
            return SpaceProblems.Forbidden();
        }

        var rows = await db.EventExclusions.AsNoTracking().Where(exclusion => exclusion.EventId == eventId).OrderBy(exclusion => exclusion.CreatedAt).ToListAsync(ct);
        var authors = await views.AuthorsAsync(rows.Select(row => row.UserId), ct);
        return Results.Ok(rows.Where(row => authors.ContainsKey(row.UserId)).Select(row => authors[row.UserId]).ToList());
    }
}
