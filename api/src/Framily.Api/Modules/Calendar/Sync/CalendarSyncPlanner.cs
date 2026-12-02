using System.Security.Cryptography;
using System.Text;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Events;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed record PlannedItem(string ItemType, Guid ItemId, OutboundEvent Event, string Hash);

public sealed class CalendarSyncPlanner(
    FramilyDbContext db, CalendarQueries queries, IOptions<AccountsOptions> accounts, TimeProvider clock)
{
    public string WebBase => accounts.Value.WebBaseUrl.TrimEnd('/');

    public static string Hash(OutboundEvent item)
    {
        var text = string.Join(
            '\u001f',
            item.Title,
            item.Description,
            item.Location,
            item.AllDay,
            item.Start.UtcDateTime.Ticks,
            item.End.UtcDateTime.Ticks,
            item.StartDay.DayNumber,
            item.EndDayExclusive.DayNumber,
            item.Tentative,
            item.Free,
            item.YearlyRecurrence,
            item.SourceUrl);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static OutboundEvent ForEvent(Event item, bool tentative, string webBase)
    {
        var url = $"{webBase}/spaces/{item.SpaceId}/events/{item.Id}";
        var description = string.IsNullOrWhiteSpace(item.Description) ? $"Open in Framily: {url}" : $"{item.Description}\n\nOpen in Framily: {url}";
        if (item.AllDay)
        {
            var zone = CalendarFeedService.ResolveZone(item.TimeZone);
            var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.StartsAt, zone).DateTime);
            var last = item.EndsAt is { } end ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, zone).DateTime) : first;
            if (last < first)
            {
                last = first;
            }

            var midnight = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            return new OutboundEvent(item.Title, description, item.Location, true, midnight, midnight.AddDays(1), first, last.AddDays(1), tentative, false, false, url);
        }

        var finish = item.EndsAt ?? item.StartsAt.AddHours(1);
        var day = DateOnly.FromDateTime(item.StartsAt.UtcDateTime);
        return new OutboundEvent(item.Title, description, item.Location, false, item.StartsAt, finish, day, day.AddDays(1), tentative, false, false, url);
    }

    public static OutboundEvent ForBirthday(BirthdayPerson person)
    {
        var title = person.Locale == "nl" ? $"Verjaardag van {person.DisplayName}" : $"{person.DisplayName}'s birthday";
        return Yearly(title, null, person.Birthday, true);
    }

    public static OutboundEvent ForDate(ImportantDate item) => Yearly(item.Title, item.Notes, item.Date, item.RepeatsYearly);

    private static OutboundEvent Yearly(string title, string? notes, DateOnly day, bool repeats)
    {
        var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return new OutboundEvent(title, string.IsNullOrWhiteSpace(notes) ? null : notes, null, true, midnight, midnight.AddDays(1), day, day.AddDays(1), false, true, repeats, null);
    }

    public async Task<List<PlannedItem>> PlanAsync(CalendarConnection connection, CancellationToken cancellationToken)
    {
        var planned = new List<PlannedItem>();
        var userId = connection.UserId;
        var spaces = await queries.SpacesAsync(userId, null, cancellationToken);
        var webBase = WebBase;

        var eventSpaces = connection.SyncEvents ? spaces.Where(space => space.EventsEnabled).Select(space => space.Id).ToList() : [];
        if (eventSpaces.Count > 0)
        {
            var now = clock.GetUtcNow();
            var windowStart = now.AddDays(-CalendarRules.FeedDaysBack);
            var windowEnd = now.AddDays(CalendarRules.FeedDaysAhead);
            var rows = await (
                    from item in EventsModule.VisibleEvents(db, userId).AsNoTracking()
                    join rsvp in db.EventRsvps.AsNoTracking() on item.Id equals rsvp.EventId
                    where rsvp.UserId == userId
                        && rsvp.Status != RsvpStatus.Declined
                        && eventSpaces.Contains(item.SpaceId)
                        && item.StartsAt >= windowStart
                        && item.StartsAt <= windowEnd
                    orderby item.StartsAt, item.Id
                    select new { Item = item, rsvp.Status })
                .Take(CalendarRules.MaxFeedEvents)
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                var outbound = ForEvent(row.Item, row.Status == RsvpStatus.Maybe, webBase);
                planned.Add(new PlannedItem(CalendarRules.ItemTypes.Event, row.Item.Id, outbound, Hash(outbound)));
            }
        }

        var dateSpaces = connection.SyncDates ? spaces.Where(space => space.DatesEnabled).Select(space => space.Id).ToList() : [];
        if (dateSpaces.Count > 0)
        {
            var people = (await queries.BirthdaysAsync(dateSpaces, cancellationToken))
                .GroupBy(person => person.UserId)
                .Select(group => group.First())
                .OrderBy(person => person.UserId);
            foreach (var person in people)
            {
                var outbound = ForBirthday(person);
                planned.Add(new PlannedItem(CalendarRules.ItemTypes.Birthday, person.UserId, outbound, Hash(outbound)));
            }

            foreach (var item in (await queries.DatesAsync(dateSpaces, cancellationToken)).OrderBy(date => date.Id))
            {
                var outbound = ForDate(item);
                planned.Add(new PlannedItem(CalendarRules.ItemTypes.ImportantDate, item.Id, outbound, Hash(outbound)));
            }
        }

        return planned;
    }
}
