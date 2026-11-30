using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Events;

public sealed class EventsPersonalData(FramilyDbContext db, IMediaStorage storage, ILogger<EventsPersonalData> logger) : IPersonalDataSource
{
    public string Name => "Events";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var created = await db.Events
            .AsNoTracking()
            .Where(item => item.CreatedById == userId && item.DeletedAt == null)
            .OrderBy(item => item.StartsAt)
            .Select(item => new
            {
                item.Id,
                item.SpaceId,
                item.Title,
                item.Description,
                item.StartsAt,
                item.EndsAt,
                item.TimeZone,
                item.AllDay,
                item.Location,
                item.Capacity,
                item.CoverImageKey,
                item.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var rsvps = await db.EventRsvps
            .AsNoTracking()
            .Where(rsvp => rsvp.UserId == userId)
            .OrderBy(rsvp => rsvp.RespondedAt)
            .Select(rsvp => new { rsvp.EventId, Status = rsvp.Status.ToString(), rsvp.RespondedAt })
            .ToListAsync(cancellationToken);
        return new { Events = created, Rsvps = rsvps };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        var keys = await db.Events
            .Where(item => item.CreatedById == userId && item.CoverImageKey != null)
            .Select(item => item.CoverImageKey!)
            .ToListAsync(cancellationToken);

        await db.EventRsvps.Where(rsvp => rsvp.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.EventExclusions.Where(exclusion => exclusion.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Events.Where(item => item.CreatedById == userId).ExecuteDeleteAsync(cancellationToken);

        foreach (var key in keys)
        {
            try
            {
                await storage.DeleteAsync(key, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Could not delete cover image object {Key} while deleting an account", key);
            }
        }
    }
}
