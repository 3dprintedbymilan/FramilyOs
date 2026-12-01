using Framily.Api.Modules.Feed;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Events;

public sealed record EventRequest(
    string? Title,
    string? Description,
    DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt,
    string? TimeZone,
    bool? AllDay,
    string? Location,
    int? Capacity,
    string? CoverImageKey,
    bool? RsvpClosed);

public sealed record RsvpRequest(string? Status);

public sealed record EventView(
    Guid Id,
    Guid SpaceId,
    string Title,
    string? Description,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    string TimeZone,
    bool AllDay,
    string? Location,
    string? CoverImageUrl,
    string? CoverImageKey,
    int? Capacity,
    bool RsvpClosed,
    AuthorView CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    int GoingCount,
    int MaybeCount,
    int DeclinedCount,
    string? MyRsvp,
    bool CanManage);

public sealed record AttendeeView(AuthorView User, string Status, DateTimeOffset RespondedAt);

public sealed record EventPage(IReadOnlyList<EventView> Items, string? NextCursor);

public sealed record UpcomingItem(EventView Event, string SpaceName);

public sealed class EventViews(FramilyDbContext db, IMediaStorage storage, IOptions<StorageOptions> storageOptions)
{

    public async Task<List<EventView>> EventsAsync(
        IReadOnlyList<Event> events, Guid viewerId, IReadOnlyDictionary<Guid, SpaceRole> roles, CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return [];
        }

        var eventIds = events.Select(item => item.Id).ToList();
        var authors = await AuthorsAsync(events.Select(item => item.CreatedById), cancellationToken);
        var counts = await db.EventRsvps
            .AsNoTracking()
            .Where(rsvp => eventIds.Contains(rsvp.EventId))
            .GroupBy(rsvp => new { rsvp.EventId, rsvp.Status })
            .Select(group => new { group.Key.EventId, group.Key.Status, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var mine = await db.EventRsvps
            .AsNoTracking()
            .Where(rsvp => eventIds.Contains(rsvp.EventId) && rsvp.UserId == viewerId)
            .ToDictionaryAsync(rsvp => rsvp.EventId, rsvp => rsvp.Status, cancellationToken);

        int CountOf(Guid eventId, RsvpStatus status) =>
            counts.Where(row => row.EventId == eventId && row.Status == status).Select(row => row.Count).FirstOrDefault();

        return events.Select(item => new EventView(
            item.Id,
            item.SpaceId,
            item.Title,
            item.Description,
            item.StartsAt,
            item.EndsAt,
            item.TimeZone,
            item.AllDay,
            item.Location,
            item.CoverImageKey is null ? null : storage.CreateDownloadUrl(item.CoverImageKey, storageOptions.Value.DownloadUrlLifetime).ToString(),
            item.CoverImageKey,
            item.Capacity,
            item.RsvpClosed,
            authors[item.CreatedById],
            item.CreatedAt,
            item.UpdatedAt,
            CountOf(item.Id, RsvpStatus.Going),
            CountOf(item.Id, RsvpStatus.Maybe),
            CountOf(item.Id, RsvpStatus.Declined),
            mine.TryGetValue(item.Id, out var status) ? status.ToString() : null,
            item.CreatedById == viewerId || (roles.TryGetValue(item.SpaceId, out var role) && role >= SpaceRole.Admin))).ToList();
    }

    public async Task<EventView> EventAsync(Event item, Guid viewerId, SpaceRole role, CancellationToken cancellationToken) =>
        (await EventsAsync([item], viewerId, new Dictionary<Guid, SpaceRole> { [item.SpaceId] = role }, cancellationToken))[0];

    public async Task<Dictionary<Guid, AuthorView>> AuthorsAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new AuthorView(user.Id, user.DisplayName, user.AvatarKey != null))
            .ToDictionaryAsync(author => author.UserId, cancellationToken);
    }
}
