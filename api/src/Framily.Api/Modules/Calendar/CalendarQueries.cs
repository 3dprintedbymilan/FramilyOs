using System.Globalization;
using Framily.Api.Modules.Events;
using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Trips;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Calendar;

public sealed record CalendarItem(
    string Type,
    Guid Id,
    Guid SpaceId,
    string SpaceName,
    string Title,
    string Start,
    string? End,
    bool AllDay,
    string? TimeZone,
    string? MyRsvp,
    int? Turning,
    string? Kind,
    Guid? UserId,
    Guid? ConnectionId = null,
    string? CalendarName = null,
    string? Location = null,
    Guid? ListId = null,
    Guid? TripId = null);

public sealed record CalendarSpace(Guid Id, string Name, bool EventsEnabled, bool DatesEnabled, bool ListsEnabled = false, bool TripsEnabled = false);

public sealed record BirthdayPerson(Guid SpaceId, Guid UserId, string DisplayName, DateOnly Birthday, string Locale);

public sealed class CalendarQueries(FramilyDbContext db)
{
    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss.FFF'Z'";

    public static string FormatInstant(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString(InstantFormat, CultureInfo.InvariantCulture);

    public static string FormatDay(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<List<CalendarSpace>> SpacesAsync(Guid userId, Guid? onlySpaceId, CancellationToken cancellationToken)
    {
        var rows = await db.SpaceMembers
            .AsNoTracking()
            .Where(member => member.UserId == userId && (onlySpaceId == null || member.SpaceId == onlySpaceId))
            .Join(db.Spaces, member => member.SpaceId, space => space.Id, (member, space) => new { space.Id, space.Name, space.Type })
            .ToListAsync(cancellationToken);
        var ids = rows.Select(row => row.Id).ToList();
        var overrides = await db.SpaceModuleSettings
            .AsNoTracking()
            .Where(setting => ids.Contains(setting.SpaceId) && (setting.Key == EventRules.ModuleKey || setting.Key == CalendarRules.ModuleKey || setting.Key == ListRules.ModuleKey || setting.Key == TripRules.ModuleKey))
            .ToListAsync(cancellationToken);

        bool Enabled(Guid spaceId, Spaces.SpaceType type, string key) =>
            overrides.FirstOrDefault(setting => setting.SpaceId == spaceId && setting.Key == key) is { } stored
                ? stored.Enabled
                : Spaces.SpaceModuleCatalog.IsEnabledByDefault(type, key);

        return rows
            .Select(row => new CalendarSpace(
                row.Id, row.Name, Enabled(row.Id, row.Type, EventRules.ModuleKey), Enabled(row.Id, row.Type, CalendarRules.ModuleKey),
                Enabled(row.Id, row.Type, ListRules.ModuleKey), Enabled(row.Id, row.Type, TripRules.ModuleKey)))
            .OrderBy(space => space.Name, StringComparer.Ordinal)
            .ThenBy(space => space.Id)
            .ToList();
    }

    public async Task<List<BirthdayPerson>> BirthdaysAsync(IReadOnlyCollection<Guid> spaceIds, CancellationToken cancellationToken) =>
        await db.SpaceMembers
            .AsNoTracking()
            .Where(member => spaceIds.Contains(member.SpaceId))
            .Join(db.Users, member => member.UserId, user => user.Id, (member, user) => new { member.SpaceId, user })
            .Where(row => row.user.Birthday != null && row.user.ShareBirthday)
            .Select(row => new BirthdayPerson(row.SpaceId, row.user.Id, row.user.DisplayName, row.user.Birthday!.Value, row.user.Locale))
            .ToListAsync(cancellationToken);

    public async Task<List<ImportantDate>> DatesAsync(IReadOnlyCollection<Guid> spaceIds, CancellationToken cancellationToken) =>
        await db.ImportantDates
            .AsNoTracking()
            .Where(item => spaceIds.Contains(item.SpaceId) && item.DeletedAt == null)
            .ToListAsync(cancellationToken);

    public async Task<List<CalendarItem>> ItemsAsync(
        Guid viewerId, IReadOnlyList<CalendarSpace> spaces, DateOnly from, DateOnly to, CancellationToken cancellationToken, bool includeExternal = false)
    {
        var items = new List<(DateTimeOffset SortKey, CalendarItem Item)>();
        if (includeExternal)
        {
            var windowStart = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var windowEnd = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var imported = await db.ExternalEvents
                .AsNoTracking()
                .Where(item => item.UserId == viewerId && item.StartsAt < windowEnd && (item.EndsAt > windowStart || item.StartsAt >= windowStart))
                .OrderBy(item => item.StartsAt)
                .ThenBy(item => item.Id)
                .Take(CalendarRules.MaxRangeEvents)
                .ToListAsync(cancellationToken);
            foreach (var item in imported)
            {
                var firstDay = DateOnly.FromDateTime(item.StartsAt.UtcDateTime);
                var exclusiveEnd = DateOnly.FromDateTime(item.EndsAt.UtcDateTime);
                items.Add((item.StartsAt, new CalendarItem(
                    CalendarRules.ItemTypes.External,
                    item.Id,
                    Guid.Empty,
                    "",
                    item.Title,
                    item.AllDay ? FormatDay(firstDay) : FormatInstant(item.StartsAt),
                    item.AllDay ? FormatDay(exclusiveEnd <= firstDay ? firstDay.AddDays(1) : exclusiveEnd) : FormatInstant(item.EndsAt),
                    item.AllDay,
                    null,
                    null,
                    null,
                    null,
                    null,
                    item.ConnectionId,
                    item.CalendarName,
                    item.Location)));
            }
        }

        var names = spaces.ToDictionary(space => space.Id, space => space.Name);

        var eventSpaceIds = spaces.Where(space => space.EventsEnabled).Select(space => space.Id).ToList();
        if (eventSpaceIds.Count > 0)
        {
            var rangeStart = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var rangeEnd = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            var events = await EventsModule.VisibleEvents(db, viewerId)
                .AsNoTracking()
                .Where(item => eventSpaceIds.Contains(item.SpaceId) && item.StartsAt < rangeEnd && (item.EndsAt ?? item.StartsAt) >= rangeStart)
                .OrderBy(item => item.StartsAt)
                .ThenBy(item => item.Id)
                .Take(CalendarRules.MaxRangeEvents)
                .ToListAsync(cancellationToken);
            var eventIds = events.Select(item => item.Id).ToList();
            var mine = await db.EventRsvps
                .AsNoTracking()
                .Where(rsvp => rsvp.UserId == viewerId && eventIds.Contains(rsvp.EventId))
                .ToDictionaryAsync(rsvp => rsvp.EventId, rsvp => rsvp.Status, cancellationToken);
            foreach (var item in events)
            {
                items.Add((item.StartsAt, new CalendarItem(
                    CalendarRules.ItemTypes.Event,
                    item.Id,
                    item.SpaceId,
                    names[item.SpaceId],
                    item.Title,
                    FormatInstant(item.StartsAt),
                    item.EndsAt is { } end ? FormatInstant(end) : null,
                    item.AllDay,
                    item.TimeZone,
                    mine.TryGetValue(item.Id, out var status) ? status.ToString() : null,
                    null,
                    null,
                    null)));
            }
        }

        var dateSpaceIds = spaces.Where(space => space.DatesEnabled).Select(space => space.Id).ToList();
        if (dateSpaceIds.Count > 0)
        {
            foreach (var person in await BirthdaysAsync(dateSpaceIds, cancellationToken))
            {
                foreach (var day in CalendarDates.OccurrencesBetween(person.Birthday, true, from, to))
                {
                    items.Add((DayKey(day), new CalendarItem(
                        CalendarRules.ItemTypes.Birthday,
                        person.UserId,
                        person.SpaceId,
                        names[person.SpaceId],
                        person.DisplayName,
                        FormatDay(day),
                        null,
                        true,
                        null,
                        null,
                        day.Year - person.Birthday.Year,
                        null,
                        person.UserId)));
                }
            }

            foreach (var date in await DatesAsync(dateSpaceIds, cancellationToken))
            {
                foreach (var day in CalendarDates.OccurrencesBetween(date.Date, date.RepeatsYearly, from, to))
                {
                    items.Add((DayKey(day), new CalendarItem(
                        CalendarRules.ItemTypes.ImportantDate,
                        date.Id,
                        date.SpaceId,
                        names[date.SpaceId],
                        date.Title,
                        FormatDay(day),
                        null,
                        true,
                        null,
                        null,
                        null,
                        date.Kind.ToString(),
                        null)));
                }
            }
        }

        var listSpaceIds = spaces.Where(space => space.ListsEnabled).Select(space => space.Id).ToList();
        if (listSpaceIds.Count > 0)
        {
            var dueItems = await db.ListItems
                .AsNoTracking()
                .Where(item => !item.Done && item.DueDate != null && item.DueDate >= from && item.DueDate <= to)
                .Join(
                    db.Lists.Where(list => list.DeletedAt == null && list.ArchivedAt == null && listSpaceIds.Contains(list.SpaceId)),
                    item => item.ListId,
                    list => list.Id,
                    (item, list) => new { item.Id, item.Text, DueDate = item.DueDate!.Value, list.SpaceId, ListId = list.Id })
                .OrderBy(row => row.DueDate)
                .ThenBy(row => row.Id)
                .Take(CalendarRules.MaxRangeEvents)
                .ToListAsync(cancellationToken);
            foreach (var row in dueItems)
            {
                items.Add((DayKey(row.DueDate), new CalendarItem(
                    CalendarRules.ItemTypes.ListItem,
                    row.Id,
                    row.SpaceId,
                    names[row.SpaceId],
                    row.Text,
                    FormatDay(row.DueDate),
                    null,
                    true,
                    null,
                    null,
                    null,
                    null,
                    null,
                    ListId: row.ListId)));
            }
        }

        var tripSpaceIds = spaces.Where(space => space.TripsEnabled).Select(space => space.Id).ToList();
        if (tripSpaceIds.Count > 0)
        {
            var trips = await db.Trips
                .AsNoTracking()
                .Where(trip => trip.DeletedAt == null
                    && trip.Status != TripStatus.Cancelled
                    && tripSpaceIds.Contains(trip.SpaceId)
                    && trip.StartDate != null
                    && trip.StartDate <= to
                    && (trip.EndDate ?? trip.StartDate) >= from)
                .OrderBy(trip => trip.StartDate)
                .ThenBy(trip => trip.Id)
                .Take(CalendarRules.MaxRangeEvents)
                .ToListAsync(cancellationToken);
            foreach (var trip in trips)
            {
                var first = trip.StartDate!.Value;
                var last = trip.EndDate ?? first;
                items.Add((DayKey(first), new CalendarItem(
                    CalendarRules.ItemTypes.Trip,
                    trip.Id,
                    trip.SpaceId,
                    names[trip.SpaceId],
                    trip.Name,
                    FormatDay(first),
                    FormatDay(last.AddDays(1)),
                    true,
                    null,
                    null,
                    null,
                    null,
                    null,
                    Location: trip.Destination,
                    TripId: trip.Id)));
            }

            var rangeFirst = from;
            var rangeLast = to;
            var stops = await (
                    from item in db.TripItineraryItems.AsNoTracking()
                    join trip in db.Trips.AsNoTracking() on item.TripId equals trip.Id
                    where trip.DeletedAt == null
                        && trip.Status != TripStatus.Cancelled
                        && tripSpaceIds.Contains(trip.SpaceId)
                        && item.StartTime != null
                        && item.Day >= rangeFirst
                        && item.Day <= rangeLast
                        && db.TripParticipants.Any(participant => participant.TripId == trip.Id && participant.UserId == viewerId)
                    orderby item.Day, item.StartTime, item.Id
                    select new { item.Id, item.Title, item.Day, item.StartTime, item.EndTime, item.Location, TripId = trip.Id, trip.SpaceId })
                .Take(CalendarRules.MaxRangeEvents)
                .ToListAsync(cancellationToken);
            foreach (var stop in stops)
            {
                items.Add((new DateTimeOffset(stop.Day.ToDateTime(stop.StartTime!.Value), TimeSpan.Zero), new CalendarItem(
                    CalendarRules.ItemTypes.TripItem,
                    stop.Id,
                    stop.SpaceId,
                    names[stop.SpaceId],
                    stop.Title,
                    FloatingTime(stop.Day, stop.StartTime.Value),
                    stop.EndTime is { } stopEnd ? FloatingTime(stop.Day, stopEnd) : null,
                    false,
                    null,
                    null,
                    null,
                    null,
                    null,
                    Location: stop.Location,
                    TripId: stop.TripId)));
            }

            var festivals = await db.Festivals
                .AsNoTracking()
                .Where(festival => festival.DeletedAt == null
                    && tripSpaceIds.Contains(festival.SpaceId)
                    && festival.StartDate <= to
                    && festival.EndDate >= from)
                .OrderBy(festival => festival.StartDate)
                .ThenBy(festival => festival.Id)
                .Take(CalendarRules.MaxRangeEvents)
                .ToListAsync(cancellationToken);
            foreach (var festival in festivals)
            {
                items.Add((DayKey(festival.StartDate), new CalendarItem(
                    CalendarRules.ItemTypes.Festival,
                    festival.Id,
                    festival.SpaceId,
                    names[festival.SpaceId],
                    festival.Name,
                    FormatDay(festival.StartDate),
                    FormatDay(festival.EndDate.AddDays(1)),
                    true,
                    null,
                    null,
                    null,
                    null,
                    null,
                    Location: festival.Location,
                    TripId: festival.TripId)));
            }
        }

        return items
            .OrderBy(entry => entry.SortKey)
            .ThenBy(entry => entry.Item.AllDay ? 0 : 1)
            .ThenBy(entry => entry.Item.Type, StringComparer.Ordinal)
            .ThenBy(entry => entry.Item.Title, StringComparer.Ordinal)
            .ThenBy(entry => entry.Item.Id)
            .ThenBy(entry => entry.Item.SpaceId)
            .Select(entry => entry.Item)
            .ToList();
    }

    private static string FloatingTime(DateOnly day, TimeOnly time) =>
        $"{FormatDay(day)}T{time.ToString("HH':'mm", CultureInfo.InvariantCulture)}:00";

    private static DateTimeOffset DayKey(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
