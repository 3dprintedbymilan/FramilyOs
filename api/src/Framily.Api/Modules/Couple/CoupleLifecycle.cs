using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Spaces;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Couple;

public sealed class CoupleLifecycle(FramilyDbContext db, INotifier notifier, TimeProvider clock)
{
    public async Task SyncAnniversaryAsync(CoupleInfo info, Guid actorId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var existing = info.AnniversaryDateId is { } id
            ? await db.ImportantDates.FirstOrDefaultAsync(item => item.Id == id && item.SpaceId == info.SpaceId, cancellationToken)
            : null;

        if (info.StartDate is not { } start)
        {
            if (existing is { DeletedAt: null })
            {
                existing.DeletedAt = now;
            }

            info.AnniversaryDateId = null;
            return;
        }

        if (existing is null || existing.DeletedAt is not null)
        {
            var created = new ImportantDate
            {
                Id = Guid.NewGuid(),
                SpaceId = info.SpaceId,
                CreatedById = actorId,
                Title = CoupleRules.AnniversaryTitle,
                Date = start,
                Kind = ImportantDateKind.Anniversary,
                RepeatsYearly = true,
                RemindDaysBefore = CoupleRules.AnniversaryRemindDays,
                CreatedAt = now,
            };
            db.ImportantDates.Add(created);
            info.AnniversaryDateId = created.Id;
            return;
        }

        existing.Date = start;
        existing.UpdatedAt = now;
    }

    public async Task<bool> ArchiveAsync(Guid spaceId, Guid actorId, CancellationToken cancellationToken)
    {
        var space = await db.Spaces.FirstOrDefaultAsync(candidate => candidate.Id == spaceId, cancellationToken);
        if (space is null || space.Type != SpaceType.Couple || space.ArchivedAt is not null)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        space.ArchivedAt = now;
        var info = await db.CoupleInfos.FirstOrDefaultAsync(candidate => candidate.SpaceId == spaceId, cancellationToken);
        if (info?.AnniversaryDateId is { } dateId)
        {
            await db.ImportantDates
                .Where(item => item.Id == dateId && item.DeletedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, now), cancellationToken);
            info.AnniversaryDateId = null;
        }

        await db.SaveChangesAsync(cancellationToken);
        var partners = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.SpaceId == spaceId && member.UserId != actorId)
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);
        await notifier.NotifyAsync(partners, CoupleRules.Types.Ended, new CoupleNotificationPayload(spaceId, space.Name), spaceId, cancellationToken);
        return true;
    }
}

public sealed class CoupleMemberRemoval(FramilyDbContext db, CoupleLifecycle lifecycle) : ISpaceMemberRemovalHook
{
    public async Task OnMemberRemovedAsync(Guid spaceId, Guid userId, CancellationToken cancellationToken)
    {
        await db.CoupleNotes
            .Where(note => note.SpaceId == spaceId && note.AuthorId == userId && note.Visibility == NoteVisibility.Mine)
            .ExecuteDeleteAsync(cancellationToken);
        await db.CoupleNotes
            .Where(note => note.SpaceId == spaceId && note.AuthorId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(note => note.AuthorId, (Guid?)null), cancellationToken);
        await lifecycle.ArchiveAsync(spaceId, userId, cancellationToken);
    }
}

public sealed class CouplePersonalData(FramilyDbContext db, CoupleNoteVault vault, TimeProvider clock) : IPersonalDataSource
{
    public string Name => "Couple";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var infos = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId)
            .Join(db.CoupleInfos, member => member.SpaceId, info => info.SpaceId, (member, info) => new { info.SpaceId, info.StartDate, info.Nickname })
            .ToListAsync(cancellationToken);
        var timeline = await db.CoupleTimelineEntries
            .AsNoTracking()
            .Where(entry => entry.CreatedById == userId && entry.DeletedAt == null)
            .OrderBy(entry => entry.Date)
            .Select(entry => new { entry.Id, entry.SpaceId, entry.Title, entry.Body, entry.Date, Kind = entry.Kind.ToString(), entry.CreatedAt })
            .ToListAsync(cancellationToken);
        var dateNights = await db.CoupleDateNights
            .AsNoTracking()
            .Where(idea => idea.CreatedById == userId && idea.DeletedAt == null)
            .OrderBy(idea => idea.CreatedAt)
            .Select(idea => new
            {
                idea.Id,
                idea.SpaceId,
                idea.Title,
                idea.Notes,
                idea.Location,
                idea.EstimatedCostCents,
                Status = idea.Status.ToString(),
                idea.PlannedFor,
                idea.Rating,
                idea.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var sealedNotes = await db.CoupleNotes
            .AsNoTracking()
            .Where(note => note.AuthorId == userId)
            .OrderBy(note => note.CreatedAt)
            .ToListAsync(cancellationToken);
        var notes = sealedNotes
            .Select(note => new
            {
                note.Id,
                note.SpaceId,
                Title = vault.Open(note.TitleCipher),
                Body = vault.Open(note.BodyCipher) ?? "",
                Visibility = note.Visibility.ToString(),
                note.CreatedAt,
                note.UpdatedAt,
            })
            .ToList();
        return new { Relationships = infos, Timeline = timeline, DateNights = dateNights, Notes = notes };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.CoupleNotes.Where(note => note.AuthorId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.CoupleTimelineEntries.Where(entry => entry.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(entry => entry.CreatedById, (Guid?)null), cancellationToken);
        await db.CoupleDateNights.Where(idea => idea.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(idea => idea.CreatedById, (Guid?)null), cancellationToken);
        await db.CoupleInfos.Where(info => info.UpdatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(info => info.UpdatedById, (Guid?)null), cancellationToken);

        var now = clock.GetUtcNow();
        await db.ImportantDates
            .Where(item => item.DeletedAt == null
                && db.CoupleInfos.Any(info => info.AnniversaryDateId == item.Id
                    && db.Spaces.Any(space => space.Id == info.SpaceId && space.ArchivedAt != null)))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, now), cancellationToken);
    }
}
