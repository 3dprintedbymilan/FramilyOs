using System.Globalization;
using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Couple;

public sealed partial class CoupleModule
{
    private sealed record ParsedEntry(string Title, string? Body, DateOnly Date, TimelineKind Kind, Guid[] MediaItemIds);

    private static IQueryable<CoupleTimelineEntry> ActiveEntries(FramilyDbContext db, Guid spaceId) =>
        db.CoupleTimelineEntries.Where(entry => entry.SpaceId == spaceId && entry.DeletedAt == null);

    private static async Task<(ParsedEntry? Value, ValidationFailure Failure)> ParseEntryAsync(
        TimelineEntryRequest request, Guid spaceId, FramilyDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var failure = new ValidationFailure();
        var title = request.Title?.Trim();
        CheckText(failure, "title", title, 1, CoupleRules.MaxTimelineTitleLength, "The title");
        var body = InputText.Clean(request.Body);
        if (body is not null)
        {
            CheckText(failure, "body", body, 0, CoupleRules.MaxTimelineBodyLength, "The text");
        }

        var date = default(DateOnly);
        if (!InputText.TryParseDate(request.Date, out date))
        {
            failure.Add("date", "The date must be formatted as YYYY-MM-DD.");
        }
        else if (date < CalendarRules.EarliestDate || date > CalendarDates.Today(clock).AddYears(1))
        {
            failure.Add("date", "The date must be between 1900-01-01 and one year ahead.");
        }

        var kind = TimelineKind.Moment;
        if (request.Kind is not null && !TryEnum(request.Kind, out kind))
        {
            failure.Add("kind", "The kind must be Moment, Trip, Milestone, Photo or Note.");
        }

        var media = request.MediaItemIds?.Distinct().ToArray() ?? [];
        if (media.Length > CoupleRules.MaxMediaPerEntry)
        {
            failure.Add("mediaItemIds", $"At most {CoupleRules.MaxMediaPerEntry} photos or videos can be attached.");
        }
        else if (media.Length > 0)
        {
            var known = await db.MediaItems
                .AsNoTracking()
                .CountAsync(item => item.SpaceId == spaceId && item.DeletedAt == null && media.Contains(item.Id), cancellationToken);
            if (known != media.Length)
            {
                failure.Add("mediaItemIds", "Every attached item must exist in this space.");
            }
        }

        return failure.Any ? (null, failure) : (new ParsedEntry(title!, body, date, kind, media), failure);
    }

    private static string EntryCursor(CoupleTimelineEntry entry) => KeysetCursor.Encode($"{entry.Date.DayNumber}.{entry.Id:N}");

    private static bool TryDecodeEntryCursor(string? cursor, out DateOnly date, out Guid id)
    {
        date = default;
        id = default;
        var parts = KeysetCursor.Split(cursor, 2);
        if (parts is null
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var dayNumber)
            || dayNumber > DateOnly.MaxValue.DayNumber)
        {
            return false;
        }

        date = DateOnly.FromDayNumber(dayNumber);
        return Guid.TryParseExact(parts[1], "N", out id);
    }

    private static async Task<IResult> CreateEntryAsync(
        Guid id, TimelineEntryRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, IAuditLog audit,
        INotifier notifier, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = await ParseEntryAsync(request, id, db, clock, cancellationToken);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await ActiveEntries(db, id).CountAsync(cancellationToken) >= CoupleRules.MaxEntriesPerSpace)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", $"A couple space can hold at most {CoupleRules.MaxEntriesPerSpace} timeline entries.");
        }

        var entry = new CoupleTimelineEntry
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            CreatedById = membership.UserId,
            Title = parsed.Title,
            Body = parsed.Body,
            Date = parsed.Date,
            Kind = parsed.Kind,
            MediaItemIds = parsed.MediaItemIds,
            CreatedAt = clock.GetUtcNow(),
        };
        db.CoupleTimelineEntries.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.timeline.created", membership.UserId, id, "TimelineEntry", entry.Id, new { kind = entry.Kind.ToString() }, cancellationToken);

        var partners = await PartnersAsync(db, id, membership.UserId, cancellationToken);
        var payload = new CoupleNotificationPayload(
            id,
            await SpaceNameAsync(db, id, cancellationToken),
            entry.Id,
            entry.Kind.ToString(),
            entry.Kind == TimelineKind.Note ? null : entry.Title,
            await DisplayNameAsync(db, membership.UserId, cancellationToken));
        await notifier.NotifyAsync(partners, CoupleRules.Types.TimelineAdded, payload, id, cancellationToken);

        return Results.Created($"/api/spaces/{id}/couple/timeline/{entry.Id}", (await views.EntriesAsync(id, [entry], cancellationToken))[0]);
    }

    private static async Task<IResult> ListEntriesAsync(
        Guid id, string? include, string? cursor, int? limit, HttpContext http, FramilyDbContext db, CoupleViews views, TimeProvider clock, CancellationToken cancellationToken)
    {
        var withMilestones = false;
        if (include is not null)
        {
            if (!string.Equals(include, "milestones", StringComparison.OrdinalIgnoreCase))
            {
                return ValidationFailure.Single("include", "Only include=milestones is supported.");
            }

            withMilestones = true;
        }

        var query = ActiveEntries(db, id).AsNoTracking();
        DateOnly? upper = null;
        if (cursor is not null)
        {
            if (!TryDecodeEntryCursor(cursor, out var cursorDate, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            upper = cursorDate;
            query = query.Where(entry => entry.Date < cursorDate || (entry.Date == cursorDate && entry.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var rows = await query.OrderByDescending(entry => entry.Date).ThenByDescending(entry => entry.Id).Take(take + 1).ToListAsync(cancellationToken);
        var page = rows.Take(take).ToList();
        var hasNext = rows.Count > take;
        var next = hasNext ? EntryCursor(page[^1]) : null;
        var entries = await views.EntriesAsync(id, page, cancellationToken);
        if (!withMilestones)
        {
            return Results.Ok(new CursorPage<TimelineEntryView>(entries, next));
        }

        var items = new List<(DateOnly Date, int Order, object Item)>();
        items.AddRange(entries.Select(entry => (entry.Date, 1, (object)new TimelineEntryItem(
            "entry", entry.Id, entry.SpaceId, entry.Title, entry.Body, entry.Date, entry.Kind, entry.MediaItemIds, entry.Media, entry.CreatedBy, entry.CreatedAt, entry.UpdatedAt, entry.CanManage))));
        var start = await db.CoupleInfos.AsNoTracking().Where(candidate => candidate.SpaceId == id).Select(candidate => candidate.StartDate).FirstOrDefaultAsync(cancellationToken);
        if (start is { } together)
        {
            var lower = hasNext ? page[^1].Date : (DateOnly?)null;
            items.AddRange(CoupleMilestones.All(together, CalendarDates.Today(clock))
                .Where(milestone => milestone.Reached
                    && (upper is null || milestone.Date <= upper)
                    && (lower is null || milestone.Date > lower))
                .Select(milestone => (milestone.Date, 0, (object)new TimelineMilestoneItem("milestone", milestone.Key, milestone.Label, milestone.Date, milestone.DaysFromStart))));
        }

        var merged = items.OrderByDescending(row => row.Date).ThenBy(row => row.Order).Select(row => row.Item).ToList();
        return Results.Ok(new CursorPage<object>(merged, next));
    }

    private static async Task<IResult> GetEntryAsync(Guid id, Guid entryId, FramilyDbContext db, CoupleViews views, CancellationToken cancellationToken)
    {
        var entry = await ActiveEntries(db, id).AsNoTracking().FirstOrDefaultAsync(row => row.Id == entryId, cancellationToken);
        return entry is null ? SpaceProblems.NotFound() : Results.Ok((await views.EntriesAsync(id, [entry], cancellationToken))[0]);
    }

    private static async Task<IResult> UpdateEntryAsync(
        Guid id, Guid entryId, TimelineEntryRequest request, HttpContext http, FramilyDbContext db, CoupleViews views,
        IAuditLog audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var entry = await ActiveEntries(db, id).FirstOrDefaultAsync(row => row.Id == entryId, cancellationToken);
        if (entry is null)
        {
            return SpaceProblems.NotFound();
        }

        var (parsed, failure) = await ParseEntryAsync(request, id, db, clock, cancellationToken);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        entry.Title = parsed.Title;
        entry.Body = parsed.Body;
        entry.Date = parsed.Date;
        entry.Kind = parsed.Kind;
        entry.MediaItemIds = parsed.MediaItemIds;
        entry.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.timeline.updated", membership.UserId, id, "TimelineEntry", entry.Id, new { kind = entry.Kind.ToString() }, cancellationToken);
        return Results.Ok((await views.EntriesAsync(id, [entry], cancellationToken))[0]);
    }

    private static async Task<IResult> DeleteEntryAsync(
        Guid id, Guid entryId, HttpContext http, FramilyDbContext db, IAuditLog audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var entry = await ActiveEntries(db, id).FirstOrDefaultAsync(row => row.Id == entryId, cancellationToken);
        if (entry is null)
        {
            return SpaceProblems.NotFound();
        }

        entry.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(audit, "couple.timeline.deleted", membership.UserId, id, "TimelineEntry", entry.Id, null, cancellationToken);
        return Results.NoContent();
    }
}
