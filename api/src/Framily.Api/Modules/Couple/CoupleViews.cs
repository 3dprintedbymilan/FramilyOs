using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Couple;

public sealed class CoupleViews(FramilyDbContext db, MemberAuthors authors, CoupleNoteVault vault, TimeProvider clock)
{
    public async Task<RelationshipInfo> InfoAsync(Guid spaceId, Guid viewerId, CancellationToken cancellationToken)
    {
        var info = await db.CoupleInfos.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.SpaceId == spaceId, cancellationToken);
        var today = CalendarDates.Today(clock);
        var partnerId = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && member.UserId != viewerId)
            .OrderBy(member => member.JoinedAt)
            .Select(member => (Guid?)member.UserId)
            .FirstOrDefaultAsync(cancellationToken);
        MemberAuthor? partner = null;
        if (partnerId is not null)
        {
            partner = (await authors.ResolveAsync(spaceId, [partnerId], cancellationToken))(partnerId);
        }

        var start = info?.StartDate;
        return new RelationshipInfo(
            spaceId,
            start,
            info?.Nickname,
            start is { } value ? CoupleMilestones.Shown(value, today) : [],
            start is { } begin ? CoupleMilestones.NextAnniversary(begin, today) : null,
            CoupleMilestones.DaysTogether(start, today),
            partner);
    }

    public async Task<List<TimelineEntryView>> EntriesAsync(Guid spaceId, IReadOnlyList<CoupleTimelineEntry> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var author = await authors.ResolveAsync(spaceId, rows.Select(row => row.CreatedById), cancellationToken);
        return rows.Select(row => new TimelineEntryView(
                row.Id, row.SpaceId, row.Title, row.Body, row.Date, row.Kind.ToString(), row.MediaItemIds,
                author(row.CreatedById), row.CreatedAt, row.UpdatedAt, true))
            .ToList();
    }

    public async Task<List<DateNightIdeaView>> DateNightsAsync(Guid spaceId, IReadOnlyList<CoupleDateNight> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var live = await LiveEventsAsync(rows, cancellationToken);
        var author = await authors.ResolveAsync(spaceId, rows.Select(row => row.CreatedById), cancellationToken);
        return rows.Select(row => DateNight(row, live, author(row.CreatedById))).ToList();
    }

    public async Task<HashSet<Guid>> LiveEventsAsync(IEnumerable<CoupleDateNight> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Where(row => row.EventId != null).Select(row => row.EventId!.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return (await db.Events
            .AsNoTracking()
            .Where(item => ids.Contains(item.Id) && item.DeletedAt == null)
            .Select(item => item.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    public static DateNightStatus EffectiveStatus(CoupleDateNight row, HashSet<Guid> liveEvents) =>
        row.Status == DateNightStatus.Planned && (row.EventId is null || !liveEvents.Contains(row.EventId.Value))
            ? DateNightStatus.Idea
            : row.Status;

    public static DateNightIdeaView DateNight(CoupleDateNight row, HashSet<Guid> liveEvents, MemberAuthor createdBy)
    {
        var status = EffectiveStatus(row, liveEvents);
        var reverted = row.Status == DateNightStatus.Planned && status == DateNightStatus.Idea;
        return new DateNightIdeaView(
            row.Id,
            row.SpaceId,
            row.Title,
            row.Notes,
            row.Location,
            row.EstimatedCostCents,
            status.ToString(),
            reverted ? null : row.PlannedFor,
            reverted ? null : row.EventId,
            createdBy,
            row.CreatedAt,
            row.Rating,
            row.DoneAt);
    }

    public PrivateNoteView Note(CoupleNote note, Guid viewerId, MemberAuthor? author) =>
        new(
            note.Id,
            vault.Open(note.TitleCipher),
            vault.Open(note.BodyCipher) ?? "",
            note.Visibility.ToString(),
            note.CreatedAt,
            note.UpdatedAt,
            note.AuthorId == viewerId,
            author);

    public async Task<List<PrivateNoteView>> NotesAsync(Guid spaceId, IReadOnlyList<CoupleNote> rows, Guid viewerId, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return [];
        }

        var author = await authors.ResolveAsync(spaceId, rows.Select(row => row.AuthorId), cancellationToken);
        return rows.Select(row => Note(row, viewerId, row.Visibility == NoteVisibility.Shared ? author(row.AuthorId) : null)).ToList();
    }
}
