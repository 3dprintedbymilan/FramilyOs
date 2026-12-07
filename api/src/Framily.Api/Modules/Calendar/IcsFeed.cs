using System.Globalization;
using System.Text;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Events;
using Framily.Api.Modules.Trips;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Framily.Api.Modules.Calendar;

public sealed class IcsWriter
{
    public const int MaxLineOctets = 75;
    private readonly StringBuilder output = new();

    public static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var builder = new StringBuilder(text.Length + 8);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            switch (character)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case ';':
                    builder.Append("\\;");
                    break;
                case ',':
                    builder.Append("\\,");
                    break;
                case '\r':
                    builder.Append("\\n");
                    if (index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        index++;
                    }

                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\t':
                    builder.Append(' ');
                    break;
                default:
                    if (!char.IsControl(character))
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        return builder.ToString();
    }

    public static string Fold(string line)
    {
        var builder = new StringBuilder(line.Length + 8);
        var octets = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (octets + size > MaxLineOctets)
            {
                builder.Append("\r\n ");
                octets = 1;
            }

            builder.Append(rune.ToString());
            octets += size;
        }

        return builder.ToString();
    }

    public IcsWriter Line(string name, string value)
    {
        output.Append(Fold($"{name}:{value}")).Append("\r\n");
        return this;
    }

    public IcsWriter Text(string name, string? value) => Line(name, Escape(value));

    public IcsWriter Begin(string component) => Line("BEGIN", component);

    public IcsWriter End(string component) => Line("END", component);

    public static string Instant(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    public static string Day(DateOnly value) => value.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    public override string ToString() => output.ToString();
}

public sealed class CalendarFeedService(
    FramilyDbContext db, CalendarQueries queries, IOptions<AccountsOptions> accounts, TimeProvider clock)
{
    public async Task<string?> BuildAsync(string tokenHash, CancellationToken cancellationToken)
    {
        var owner = await (
                from feed in db.CalendarFeeds.AsNoTracking()
                join user in db.Users.AsNoTracking() on feed.UserId equals user.Id
                where feed.TokenHash == tokenHash
                select new { user.Id })
            .FirstOrDefaultAsync(cancellationToken);
        return owner is null ? null : await RenderAsync(owner.Id, cancellationToken);
    }

    public async Task<string> RenderAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var webBase = accounts.Value.WebBaseUrl.TrimEnd('/');
        var spaces = await queries.SpacesAsync(userId, null, cancellationToken);
        var writer = new IcsWriter()
            .Begin("VCALENDAR")
            .Line("VERSION", "2.0")
            .Line("PRODID", "-//Framily//Calendar//EN")
            .Line("CALSCALE", "GREGORIAN")
            .Line("METHOD", "PUBLISH")
            .Text("X-WR-CALNAME", "Framily")
            .Line("REFRESH-INTERVAL;VALUE=DURATION", "PT1H")
            .Line("X-PUBLISHED-TTL", "PT1H");
        var stamp = IcsWriter.Instant(now);

        var eventSpaces = spaces.Where(space => space.EventsEnabled).Select(space => space.Id).ToList();
        if (eventSpaces.Count > 0)
        {
            var windowStart = now.AddDays(-CalendarRules.FeedDaysBack);
            var windowEnd = now.AddDays(CalendarRules.FeedDaysAhead);
            var events = await EventsModule.VisibleEvents(db, userId)
                .AsNoTracking()
                .Where(item => eventSpaces.Contains(item.SpaceId)
                    && item.StartsAt >= windowStart
                    && item.StartsAt <= windowEnd
                    && db.EventRsvps.Any(rsvp => rsvp.EventId == item.Id && rsvp.UserId == userId && rsvp.Status != RsvpStatus.Declined))
                .OrderBy(item => item.StartsAt)
                .ThenBy(item => item.Id)
                .Take(CalendarRules.MaxFeedEvents)
                .ToListAsync(cancellationToken);
            foreach (var item in events)
            {
                WriteEvent(writer, item, stamp, webBase);
            }
        }

        var dateSpaces = spaces.Where(space => space.DatesEnabled).Select(space => space.Id).ToList();
        if (dateSpaces.Count > 0)
        {
            var year = now.UtcDateTime.Year;
            var people = (await queries.BirthdaysAsync(dateSpaces, cancellationToken))
                .GroupBy(person => person.UserId)
                .Select(group => group.First())
                .OrderBy(person => person.UserId);
            foreach (var person in people)
            {
                WriteBirthday(writer, person, year, stamp);
            }

            var dates = (await queries.DatesAsync(dateSpaces, cancellationToken)).OrderBy(item => item.Id);
            foreach (var item in dates)
            {
                WriteImportantDate(writer, item, stamp);
            }
        }

        var tripSpaces = spaces.Where(space => space.TripsEnabled).Select(space => space.Id).ToList();
        if (tripSpaces.Count > 0)
        {
            var firstDay = DateOnly.FromDateTime(now.AddDays(-CalendarRules.FeedDaysBack).UtcDateTime);
            var lastDay = DateOnly.FromDateTime(now.AddDays(CalendarRules.FeedDaysAhead).UtcDateTime);
            var trips = await db.Trips
                .AsNoTracking()
                .Where(trip => trip.DeletedAt == null
                    && trip.Status != TripStatus.Cancelled
                    && tripSpaces.Contains(trip.SpaceId)
                    && trip.StartDate != null
                    && trip.StartDate >= firstDay
                    && trip.StartDate <= lastDay
                    && db.TripParticipants.Any(participant => participant.TripId == trip.Id && participant.UserId == userId))
                .OrderBy(trip => trip.StartDate)
                .ThenBy(trip => trip.Id)
                .Take(CalendarRules.MaxFeedEvents)
                .ToListAsync(cancellationToken);
            foreach (var trip in trips)
            {
                WriteTrip(writer, trip, stamp, webBase);
            }
        }

        return writer.End("VCALENDAR").ToString();
    }

    private static void WriteTrip(IcsWriter writer, Trip trip, string stamp, string webBase)
    {
        var first = trip.StartDate!.Value;
        var last = trip.EndDate ?? first;
        writer.Begin("VEVENT")
            .Line("UID", $"trip-{trip.Id}@framily")
            .Line("DTSTAMP", stamp)
            .Line("LAST-MODIFIED", IcsWriter.Instant(trip.UpdatedAt))
            .Line("DTSTART;VALUE=DATE", IcsWriter.Day(first))
            .Line("DTEND;VALUE=DATE", IcsWriter.Day(last.AddDays(1)))
            .Text("SUMMARY", trip.Name);
        if (!string.IsNullOrWhiteSpace(trip.Destination))
        {
            writer.Text("LOCATION", trip.Destination);
        }

        if (!string.IsNullOrWhiteSpace(trip.Description))
        {
            writer.Text("DESCRIPTION", trip.Description);
        }

        writer.Line("URL", $"{webBase}/spaces/{trip.SpaceId}/trips/{trip.Id}").Line("TRANSP", "TRANSPARENT").End("VEVENT");
    }

    private static string YearlyRule(DateOnly original) =>
        original is { Month: 2, Day: 29 } ? "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1" : "FREQ=YEARLY";

    private static void WriteEvent(IcsWriter writer, Event item, string stamp, string webBase)
    {
        writer.Begin("VEVENT")
            .Line("UID", $"event-{item.Id}@framily")
            .Line("DTSTAMP", stamp)
            .Line("LAST-MODIFIED", IcsWriter.Instant(item.UpdatedAt ?? item.CreatedAt));
        if (item.AllDay)
        {
            var zone = ResolveZone(item.TimeZone);
            var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(item.StartsAt, zone).DateTime);
            var last = item.EndsAt is { } end ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, zone).DateTime) : first;
            if (last < first)
            {
                last = first;
            }

            writer.Line("DTSTART;VALUE=DATE", IcsWriter.Day(first)).Line("DTEND;VALUE=DATE", IcsWriter.Day(last.AddDays(1)));
        }
        else
        {
            writer.Line("DTSTART", IcsWriter.Instant(item.StartsAt));
            if (item.EndsAt is { } end)
            {
                writer.Line("DTEND", IcsWriter.Instant(end));
            }
        }

        writer.Text("SUMMARY", item.Title);
        if (!string.IsNullOrWhiteSpace(item.Description))
        {
            writer.Text("DESCRIPTION", item.Description);
        }

        if (!string.IsNullOrWhiteSpace(item.Location))
        {
            writer.Text("LOCATION", item.Location);
        }

        writer.Line("URL", $"{webBase}/spaces/{item.SpaceId}/events/{item.Id}").End("VEVENT");
    }

    private static void WriteBirthday(IcsWriter writer, BirthdayPerson person, int year, string stamp)
    {
        var start = CalendarDates.Occurrence(person.Birthday, year);
        var title = person.Locale == "nl" ? $"Verjaardag van {person.DisplayName}" : $"{person.DisplayName}'s birthday";
        writer.Begin("VEVENT")
            .Line("UID", $"birthday-{person.UserId}@framily")
            .Line("DTSTAMP", stamp)
            .Line("DTSTART;VALUE=DATE", IcsWriter.Day(start))
            .Line("DTEND;VALUE=DATE", IcsWriter.Day(start.AddDays(1)))
            .Line("RRULE", YearlyRule(person.Birthday))
            .Text("SUMMARY", title)
            .Line("TRANSP", "TRANSPARENT")
            .End("VEVENT");
    }

    private static void WriteImportantDate(IcsWriter writer, ImportantDate item, string stamp)
    {
        writer.Begin("VEVENT")
            .Line("UID", $"date-{item.Id}@framily")
            .Line("DTSTAMP", stamp)
            .Line("LAST-MODIFIED", IcsWriter.Instant(item.UpdatedAt ?? item.CreatedAt))
            .Line("DTSTART;VALUE=DATE", IcsWriter.Day(item.Date))
            .Line("DTEND;VALUE=DATE", IcsWriter.Day(item.Date.AddDays(1)));
        if (item.RepeatsYearly)
        {
            writer.Line("RRULE", YearlyRule(item.Date));
        }

        writer.Text("SUMMARY", item.Title);
        if (!string.IsNullOrWhiteSpace(item.Notes))
        {
            writer.Text("DESCRIPTION", item.Notes);
        }

        writer.Line("TRANSP", "TRANSPARENT").End("VEVENT");
    }

    internal static TimeZoneInfo ResolveZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}
