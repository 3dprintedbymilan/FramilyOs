using System.Text.Json;
using Framily.Api.Modules.Events;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed class CalendarSyncService(
    FramilyDbContext db,
    ICalendarProviders providers,
    CalendarTokenVault vault,
    CalendarSyncPlanner planner,
    IAuditLog audit,
    INotifier notifier,
    TimeProvider clock,
    ILogger<CalendarSyncService> logger)
{
    private const int FailuresBeforeError = 5;

    public async Task<int> SyncDueAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var due = await db.CalendarConnections
            .AsNoTracking()
            .Where(row => row.Status != CalendarSyncRules.ConnectionNeedsReauth && (row.NextAttemptAt == null || row.NextAttemptAt <= now))
            .Select(row => row.Id)
            .ToListAsync(cancellationToken);
        foreach (var id in due)
        {
            await SyncAsync(id, cancellationToken);
        }

        await db.CalendarOAuthStates.Where(row => row.ExpiresAt < now.AddDays(-1)).ExecuteDeleteAsync(cancellationToken);
        return due.Count;
    }

    public async Task SyncAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var connection = await db.CalendarConnections.FirstOrDefaultAsync(row => row.Id == connectionId, cancellationToken);
        if (connection is null || connection.Status == CalendarSyncRules.ConnectionNeedsReauth)
        {
            return;
        }

        var provider = providers.Find(connection.Provider);
        if (provider is null || !provider.IsConfigured)
        {
            return;
        }

        try
        {
            var token = await vault.AccessTokenAsync(connection, provider, cancellationToken);
            if (provider.CanWrite)
            {
                await PullAsync(connection, provider, token, cancellationToken);
                await PushAsync(connection, provider, token, cancellationToken);
            }

            await ImportAsync(connection, provider, token, cancellationToken);
            connection.LastSyncAt = clock.GetUtcNow();
            connection.LastError = null;
            connection.FailureCount = 0;
            connection.NextAttemptAt = null;
            connection.Status = CalendarSyncRules.ConnectionActive;
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (ProviderException exception)
        {
            await RecordFailureAsync(connectionId, exception, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The calendar sync of connection {ConnectionId} failed", connectionId);
            await RecordFailureAsync(connectionId, new ProviderException(ProviderFailureKind.Transient, "Unexpected failure."), cancellationToken);
        }
    }

    public async Task RecordFailureAsync(Guid connectionId, ProviderException failure, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var connection = await db.CalendarConnections.FirstOrDefaultAsync(row => row.Id == connectionId, cancellationToken);
        if (connection is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        connection.FailureCount++;
        var minutes = Math.Min(CalendarSyncRules.MaxBackoffMinutes, Math.Pow(2, Math.Min(connection.FailureCount, 10)));
        var delay = TimeSpan.FromMinutes(minutes);
        if (failure.RetryAfter is { } retry && retry > delay)
        {
            delay = retry;
        }

        var wasReauth = connection.Status == CalendarSyncRules.ConnectionNeedsReauth;
        switch (failure.Kind)
        {
            case ProviderFailureKind.Unauthorized:
                connection.Status = CalendarSyncRules.ConnectionNeedsReauth;
                connection.LastError = "The sign-in with the calendar provider expired. Reconnect to continue syncing.";
                connection.NextAttemptAt = null;
                break;
            case ProviderFailureKind.RateLimited:
                connection.LastError = "The calendar provider asked us to slow down. Retrying later.";
                connection.NextAttemptAt = now + delay;
                break;
            case ProviderFailureKind.Transient:
                connection.LastError = "The calendar provider could not be reached. Retrying later.";
                connection.NextAttemptAt = now + delay;
                break;
            default:
                connection.LastError = "The calendar provider rejected a request. Retrying later.";
                connection.NextAttemptAt = now + delay;
                break;
        }

        if (failure.Kind != ProviderFailureKind.Unauthorized && connection.FailureCount >= FailuresBeforeError)
        {
            connection.Status = CalendarSyncRules.ConnectionError;
        }

        await db.SaveChangesAsync(cancellationToken);
        logger.LogWarning("Calendar connection {ConnectionId} ({Provider}) failed with {Kind}", connection.Id, connection.Provider, failure.Kind);
        if (connection.Status == CalendarSyncRules.ConnectionNeedsReauth && !wasReauth)
        {
            await notifier.NotifyAsync([connection.UserId], CalendarSyncRules.ReauthNeededType, new { provider = connection.Provider }, null, cancellationToken);
        }
    }

    private async Task PullAsync(CalendarConnection connection, ICalendarProvider provider, string token, CancellationToken cancellationToken)
    {
        var full = connection.DeltaToken is null;
        InboundChanges inbound;
        try
        {
            inbound = await provider.ListChangesAsync(token, connection.ExternalCalendarId, connection.DeltaToken, cancellationToken);
        }
        catch (ProviderException exception) when (exception.Kind == ProviderFailureKind.DeltaExpired && connection.DeltaToken is not null)
        {
            full = true;
            inbound = await provider.ListChangesAsync(token, connection.ExternalCalendarId, null, cancellationToken);
        }

        full = full || inbound.Complete;
        var maps = await db.CalendarSyncMaps
            .Where(row => row.ConnectionId == connection.Id && row.CalendarId == connection.ExternalCalendarId)
            .ToListAsync(cancellationToken);
        var byExternalId = maps.GroupBy(row => row.ExternalEventId).ToDictionary(group => group.Key, group => group.First());
        var handled = new HashSet<string>();
        foreach (var change in inbound.Changes)
        {
            if (!byExternalId.TryGetValue(change.ExternalId, out var map) || !handled.Add(change.ExternalId))
            {
                continue;
            }

            if (change.Deleted)
            {
                await HandleDeletedAsync(connection, map, cancellationToken);
            }
            else if (change.ETag is null || change.ETag != map.ETag)
            {
                await HandleChangedAsync(connection, map, change, cancellationToken);
            }
        }

        if (full)
        {
            var seen = inbound.Changes.Where(change => !change.Deleted).Select(change => change.ExternalId).ToHashSet();
            foreach (var map in maps.Where(row => !seen.Contains(row.ExternalEventId) && !handled.Contains(row.ExternalEventId)).ToList())
            {
                await HandleDeletedAsync(connection, map, cancellationToken);
            }
        }

        connection.DeltaToken = inbound.NextToken;
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task HandleDeletedAsync(CalendarConnection connection, CalendarSyncMap map, CancellationToken cancellationToken)
    {
        if (map.ItemType == CalendarRules.ItemTypes.Event)
        {
            var rsvp = await db.EventRsvps.FirstOrDefaultAsync(row => row.EventId == map.ItemId && row.UserId == connection.UserId, cancellationToken);
            if (rsvp is not null && rsvp.Status != RsvpStatus.Declined)
            {
                rsvp.Status = RsvpStatus.Declined;
                rsvp.RespondedAt = clock.GetUtcNow();
                var spaceId = await db.Events.Where(row => row.Id == map.ItemId).Select(row => (Guid?)row.SpaceId).FirstOrDefaultAsync(cancellationToken);
                db.CalendarSyncMaps.Remove(map);
                await db.SaveChangesAsync(cancellationToken);
                await audit.RecordAsync(
                    new AuditRecord("calendar.sync.declined", connection.UserId, spaceId, "Event", map.ItemId.ToString(), Json(new { provider = connection.Provider })),
                    cancellationToken);
                return;
            }
        }

        db.CalendarSyncMaps.Remove(map);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task HandleChangedAsync(
        CalendarConnection connection, CalendarSyncMap map, InboundChange change, CancellationToken cancellationToken)
    {
        if (map.ItemType != CalendarRules.ItemTypes.Event)
        {
            map.LastPushedHash = null;
            map.ETag = change.ETag;
            return;
        }

        var item = await db.Events.FirstOrDefaultAsync(row => row.Id == map.ItemId && row.DeletedAt == null, cancellationToken);
        if (item is null)
        {
            return;
        }

        var status = await db.EventRsvps
            .Where(row => row.EventId == item.Id && row.UserId == connection.UserId)
            .Select(row => (RsvpStatus?)row.Status)
            .FirstOrDefaultAsync(cancellationToken);
        var current = CalendarSyncPlanner.ForEvent(item, status == RsvpStatus.Maybe, planner.WebBase);
        if (!Differs(item, current, change))
        {
            map.ETag = change.ETag;
            return;
        }

        var role = await db.SpaceMembers
            .Where(row => row.SpaceId == item.SpaceId && row.UserId == connection.UserId)
            .Select(row => (SpaceRole?)row.Role)
            .FirstOrDefaultAsync(cancellationToken);
        var isCreator = item.CreatedById == connection.UserId;
        var canEdit = role is not null && (isCreator || role >= SpaceRole.Admin);
        var framilyChanged = (item.UpdatedAt ?? item.CreatedAt) > map.LastPushedAt;
        var externalWins = canEdit
            && (!framilyChanged || (isCreator && change.UpdatedAt is { } updated && updated > map.LastPushedAt));
        if (!externalWins || !TryApply(item, change, out var startChanged, out var locationChanged))
        {
            map.LastPushedHash = null;
            map.ETag = change.ETag;
            return;
        }

        var now = clock.GetUtcNow();
        item.UpdatedAt = now;
        if (startChanged)
        {
            item.Reminder24hSentAt = null;
            item.Reminder1hSentAt = null;
        }

        map.ETag = change.ETag;
        map.LastPushedHash = CalendarSyncPlanner.Hash(CalendarSyncPlanner.ForEvent(item, status == RsvpStatus.Maybe, planner.WebBase));
        map.LastPushedAt = now;
        map.LastSyncedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("calendar.sync.updated", connection.UserId, item.SpaceId, "Event", item.Id.ToString(), Json(new { provider = connection.Provider, startChanged, locationChanged })),
            cancellationToken);
        if (startChanged || locationChanged)
        {
            var spaceName = await db.Spaces.Where(space => space.Id == item.SpaceId).Select(space => space.Name).FirstAsync(cancellationToken);
            var recipients = await db.EventRsvps
                .AsNoTracking()
                .Where(row => row.EventId == item.Id && row.Status != RsvpStatus.Declined && row.UserId != connection.UserId)
                .Select(row => row.UserId)
                .ToListAsync(cancellationToken);
            await notifier.NotifyAsync(
                recipients, EventRules.Types.Updated, new EventNotificationPayload(item.Id, item.Title, item.StartsAt, item.TimeZone, spaceName), item.SpaceId, cancellationToken);
        }
    }

    private static DateTimeOffset Second(DateTimeOffset value) => new(value.UtcDateTime.Ticks - value.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private static bool Differs(Event item, OutboundEvent current, InboundChange change)
    {
        if (!string.Equals(change.Title?.Trim() ?? "", item.Title, StringComparison.Ordinal)
            || !string.Equals(InputText.Clean(change.Location), InputText.Clean(item.Location), StringComparison.Ordinal)
            || change.AllDay != item.AllDay)
        {
            return true;
        }

        if (item.AllDay)
        {
            return change.StartDay != current.StartDay || change.EndDayExclusive != current.EndDayExclusive;
        }

        return change.Start is null
            || change.End is null
            || Second(change.Start.Value) != Second(current.Start)
            || Second(change.End.Value) != Second(current.End);
    }

    private static DateTimeOffset Midnight(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
    }

    private static bool TryApply(Event item, InboundChange change, out bool startChanged, out bool locationChanged)
    {
        startChanged = false;
        locationChanged = false;
        var title = change.Title?.Trim();
        var location = InputText.Clean(change.Location);
        if (string.IsNullOrEmpty(title) || title.Length > EventRules.MaxTitleLength || !InputText.IsStorable(title)
            || (location is not null && (location.Length > EventRules.MaxLocationLength || !InputText.IsStorable(location))))
        {
            return false;
        }

        DateTimeOffset startsAt;
        DateTimeOffset? endsAt;
        if (item.AllDay)
        {
            if (!change.AllDay || change.StartDay is not { } first || change.EndDayExclusive is not { } exclusive || exclusive <= first)
            {
                return false;
            }

            var zone = CalendarFeedService.ResolveZone(item.TimeZone);
            var last = exclusive.AddDays(-1);
            startsAt = Midnight(first, zone);
            endsAt = last > first ? Midnight(last, zone) : null;
        }
        else
        {
            if (change.AllDay || change.Start is not { } start || change.End is not { } end || end <= start)
            {
                return false;
            }

            startsAt = Second(start);
            endsAt = item.EndsAt is null && Second(end) == startsAt.AddHours(1) ? null : Second(end);
        }

        startChanged = startsAt != item.StartsAt;
        locationChanged = !string.Equals(location, item.Location, StringComparison.Ordinal);
        item.Title = title;
        item.Location = location;
        item.StartsAt = startsAt;
        item.EndsAt = endsAt;
        return true;
    }

    private async Task PushAsync(CalendarConnection connection, ICalendarProvider provider, string token, CancellationToken cancellationToken)
    {
        var planned = await planner.PlanAsync(connection, cancellationToken);
        var maps = await db.CalendarSyncMaps.Where(row => row.ConnectionId == connection.Id).ToListAsync(cancellationToken);
        var wanted = planned.Select(item => (item.ItemType, item.ItemId)).ToHashSet();

        foreach (var stale in maps.Where(row => !wanted.Contains((row.ItemType, row.ItemId)) || row.CalendarId != connection.ExternalCalendarId).ToList())
        {
            await provider.DeleteEventAsync(token, stale.CalendarId, stale.ExternalEventId, cancellationToken);
            db.CalendarSyncMaps.Remove(stale);
            maps.Remove(stale);
            await db.SaveChangesAsync(cancellationToken);
        }

        var index = maps.GroupBy(row => (row.ItemType, row.ItemId)).ToDictionary(group => group.Key, group => group.First());

        var now = clock.GetUtcNow();
        foreach (var item in planned)
        {
            index.TryGetValue((item.ItemType, item.ItemId), out var map);
            if (map is not null && map.LastPushedHash == item.Hash)
            {
                continue;
            }

            try
            {
                var pushed = await provider.UpsertEventAsync(token, connection.ExternalCalendarId, map?.ExternalEventId, item.Event, cancellationToken);
                if (map is null)
                {
                    db.CalendarSyncMaps.Add(new CalendarSyncMap
                    {
                        ConnectionId = connection.Id,
                        ItemType = item.ItemType,
                        ItemId = item.ItemId,
                        CalendarId = connection.ExternalCalendarId,
                        ExternalEventId = pushed.ExternalId,
                        ETag = pushed.ETag,
                        LastPushedHash = item.Hash,
                        LastPushedAt = now,
                        LastSyncedAt = now,
                    });
                }
                else
                {
                    map.ExternalEventId = pushed.ExternalId;
                    map.ETag = pushed.ETag;
                    map.LastPushedHash = item.Hash;
                    map.LastPushedAt = now;
                    map.LastSyncedAt = now;
                }

                await db.SaveChangesAsync(cancellationToken);
            }
            catch (ProviderException exception) when (exception.Kind == ProviderFailureKind.Rejected)
            {
                logger.LogWarning("The provider rejected {ItemType} {ItemId} for connection {ConnectionId}", item.ItemType, item.ItemId, connection.Id);
            }
        }
    }

    public static string? Sanitize(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (builder.Length + rune.Utf16SequenceLength > maxLength)
            {
                break;
            }

            if (System.Text.Rune.IsControl(rune))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        var clean = builder.ToString().Trim();
        return clean.Length == 0 ? null : clean;
    }

    private async Task ImportAsync(CalendarConnection connection, ICalendarProvider provider, string token, CancellationToken cancellationToken)
    {
        var wanted = connection.ImportEvents ? connection.ImportCalendarIds : Array.Empty<string>();
        await db.ExternalEvents
            .Where(row => row.ConnectionId == connection.Id && !wanted.Contains(row.CalendarId))
            .ExecuteDeleteAsync(cancellationToken);
        if (wanted.Length == 0)
        {
            connection.ImportedAt = null;
            return;
        }

        var now = clock.GetUtcNow();
        var interval = TimeSpan.FromMinutes(provider.Name == CalendarSyncRules.Ics ? CalendarSyncRules.IcsImportMinutes : CalendarSyncRules.ImportMinutes);
        if (connection.ImportedAt is { } last && now - last < interval)
        {
            return;
        }

        var calendars = (await provider.ListCalendarsAsync(token, cancellationToken))
            .GroupBy(calendar => calendar.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var pushed = (await db.CalendarSyncMaps
                .AsNoTracking()
                .Where(row => row.ConnectionId == connection.Id)
                .Select(row => row.ExternalEventId)
                .ToListAsync(cancellationToken))
            .ToHashSet();
        var from = now.AddDays(-CalendarSyncRules.ImportDaysBack);
        var to = now.AddDays(CalendarSyncRules.ImportDaysAhead);
        foreach (var calendarId in wanted)
        {
            if (!calendars.TryGetValue(calendarId, out var calendar))
            {
                await db.ExternalEvents.Where(row => row.ConnectionId == connection.Id && row.CalendarId == calendarId).ExecuteDeleteAsync(cancellationToken);
                continue;
            }

            var name = Sanitize(provider.Name == CalendarSyncRules.Ics ? connection.DisplayName ?? calendar.Name : calendar.Name, 200) ?? "Calendar";
            var items = await provider.ListWindowAsync(token, calendarId, from, to, cancellationToken);
            var existing = await db.ExternalEvents
                .Where(row => row.ConnectionId == connection.Id && row.CalendarId == calendarId)
                .ToDictionaryAsync(row => row.ExternalId, cancellationToken);
            var seen = new HashSet<string>();
            foreach (var item in items)
            {
                if (pushed.Contains(item.SeriesId) || pushed.Contains(item.ExternalId) || CalendarSyncRules.IsFramilyUid(item.SeriesId)
                    || item.ExternalId.Length > 1024 || seen.Count >= CalendarSyncRules.MaxImportedPerCalendar || !seen.Add(item.ExternalId))
                {
                    continue;
                }

                var title = Sanitize(item.Title, CalendarSyncRules.MaxImportedTitle) ?? "(No title)";
                var location = Sanitize(item.Location, CalendarSyncRules.MaxImportedTitle);
                var end = item.End < item.Start ? item.Start : item.End;
                if (existing.TryGetValue(item.ExternalId, out var row))
                {
                    row.CalendarName = name;
                    row.Title = title;
                    row.Location = location;
                    row.AllDay = item.AllDay;
                    row.StartsAt = item.Start;
                    row.EndsAt = end;
                    row.UpdatedAt = now;
                }
                else
                {
                    db.ExternalEvents.Add(new ExternalEvent
                    {
                        Id = Guid.NewGuid(),
                        ConnectionId = connection.Id,
                        UserId = connection.UserId,
                        CalendarId = calendarId,
                        CalendarName = name,
                        ExternalId = item.ExternalId,
                        Title = title,
                        Location = location,
                        AllDay = item.AllDay,
                        StartsAt = item.Start,
                        EndsAt = end,
                        UpdatedAt = now,
                    });
                }
            }

            db.ExternalEvents.RemoveRange(existing.Values.Where(row => !seen.Contains(row.ExternalId)));
            await db.SaveChangesAsync(cancellationToken);
        }

        connection.ImportedAt = now;
    }

    private static string Json(object details) => JsonSerializer.Serialize(details, JsonSerializerOptions.Web);
}
