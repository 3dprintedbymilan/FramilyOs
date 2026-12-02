using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Framily.Api.Modules.Calendar;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CalendarFeedTests : CalendarTestBase
{
    private static string TokenOf(string url) => Path.GetFileNameWithoutExtension(new Uri(url).AbsolutePath);

    private static async Task<Guid> CreateEvent(TestUser user, Guid spaceId, string title, DateTimeOffset startsAt, bool allDay = false, string? location = null)
    {
        var response = await user.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/events", new { title, startsAt, timeZone = "Europe/Brussels", allDay, location, description = "Bring, food; now" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Body(response)).GetProperty("id").GetGuid();
    }

    private static Task Rsvp(TestUser user, Guid spaceId, Guid eventId, string status) =>
        user.Client.PutAsJsonAsync($"/api/spaces/{spaceId}/events/{eventId}/rsvp", new { status });

    [Fact]
    public async Task Nothing_is_enabled_until_the_user_creates_a_feed_link()
    {
        var user = await NewUser();

        var state = await user.Client.GetFromJsonAsync<JsonElement>("/api/me/calendar-feed");

        Assert.False(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("url").ValueKind);
    }

    [Fact]
    public async Task Creating_a_feed_returns_a_url_with_a_random_url_safe_token_and_stores_only_its_hash()
    {
        var user = await NewUser();

        var url = await CreateFeed(user);

        Assert.StartsWith("http://localhost:3000/api/calendar/feed/", url);
        Assert.EndsWith(".ics", url);
        var token = TokenOf(url);
        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
        var stored = await WithDb(db => db.CalendarFeeds.AsNoTracking().SingleAsync(feed => feed.UserId == user.Id));
        Assert.Equal(CalendarModule.HashToken(token), stored.TokenHash);
        Assert.Equal(64, stored.TokenHash.Length);
        Assert.DoesNotContain(token, stored.TokenHash);
        var state = await user.Client.GetFromJsonAsync<JsonElement>("/api/me/calendar-feed");
        Assert.True(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("url").ValueKind);
        var audit = await WithDb(db => db.AuditEntries.AsNoTracking().Where(entry => entry.ActorUserId == user.Id && entry.Action.StartsWith("calendar_feed.")).ToListAsync());
        Assert.Contains(audit, entry => entry.Action == "calendar_feed.created");
        Assert.All(audit, entry => Assert.DoesNotContain(token, entry.DetailsJson ?? ""));
    }

    [Fact]
    public async Task The_feed_is_served_anonymously_as_text_calendar_with_CRLF_lines_and_a_five_minute_private_cache()
    {
        var user = await NewUser();
        var url = await CreateFeed(user);

        var response = await FetchFeed(url);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/calendar", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", response.Content.Headers.ContentType?.CharSet);
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.Equal(TimeSpan.FromSeconds(300), response.Headers.CacheControl?.MaxAge);
        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n", text);
        Assert.EndsWith("END:VCALENDAR\r\n", text);
        Assert.Contains("X-WR-CALNAME:Framily\r\n", text);
        Assert.Contains("PRODID:", text);
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
        Assert.Empty(Components(text));
    }

    [Fact]
    public async Task The_feed_contains_going_and_maybe_events_birthdays_and_important_dates_of_all_spaces()
    {
        var (owner, _, member, other, spaceId) = await CalendarSpace();
        var secondSpace = await CreateSpace(owner, "Family", "Second");
        var start = DateTimeOffset.UtcNow.AddDays(5);
        var going = await CreateEvent(member, spaceId, "Barbecue, big; fun", start, location: "Garden");
        var maybe = await CreateEvent(member, spaceId, "Maybe event", start.AddHours(1));
        var declined = await CreateEvent(member, spaceId, "Declined event", start.AddHours(2));
        var unanswered = await CreateEvent(member, spaceId, "Unanswered event", start.AddHours(3));
        var otherSpaceEvent = await CreateEvent(owner, secondSpace, "Second space event", start.AddHours(4));
        var farAway = await CreateEvent(member, spaceId, "Far away event", DateTimeOffset.UtcNow.AddDays(400));
        await Rsvp(owner, spaceId, going, "Going");
        await Rsvp(owner, spaceId, maybe, "Maybe");
        await Rsvp(owner, spaceId, declined, "Declined");
        await Rsvp(owner, spaceId, farAway, "Going");
        await Rsvp(owner, secondSpace, otherSpaceEvent, "Going");
        await SetProfile(member, "1987-05-17");
        await SetProfile(other, "1990-08-01", false);
        var yearly = (await CreateDate(member, spaceId, DateBody("Yearly date", "2020-05-17", notes: "Note, with; chars"))).GetProperty("id").GetGuid();
        var once = (await CreateDate(member, spaceId, DateBody("Once", "2030-01-02", "Custom", repeatsYearly: false))).GetProperty("id").GetGuid();
        var url = await CreateFeed(owner);

        var text = await FeedText(url);

        var uids = Uids(text);
        Assert.Contains($"event-{going}@framily", uids);
        Assert.Contains($"event-{maybe}@framily", uids);
        Assert.Contains($"event-{otherSpaceEvent}@framily", uids);
        Assert.DoesNotContain($"event-{declined}@framily", uids);
        Assert.DoesNotContain($"event-{unanswered}@framily", uids);
        Assert.DoesNotContain($"event-{farAway}@framily", uids);
        Assert.Contains($"birthday-{member.Id}@framily", uids);
        Assert.DoesNotContain($"birthday-{other.Id}@framily", uids);
        Assert.Equal(uids.Count, uids.Distinct().Count());

        var goingComponent = Components(text).Single(component => component.Contains($"UID:event-{going}@framily"));
        Assert.Contains("SUMMARY:Barbecue\\, big\\; fun", goingComponent);
        Assert.Contains("LOCATION:Garden", goingComponent);
        Assert.Contains("DESCRIPTION:Bring\\, food\\; now", goingComponent);
        Assert.Contains($"DTSTART:{start.UtcDateTime:yyyyMMdd'T'HHmmss}Z", goingComponent);
        Assert.Contains(goingComponent, line => line.StartsWith("DTSTAMP:", StringComparison.Ordinal) && line.EndsWith("Z", StringComparison.Ordinal));
        Assert.Contains($"URL:http://localhost:3000/spaces/{spaceId}/events/{going}", goingComponent);

        var birthday = Components(text).Single(component => component.Contains($"UID:birthday-{member.Id}@framily"));
        Assert.Contains("RRULE:FREQ=YEARLY", birthday);
        Assert.Contains($"DTSTART;VALUE=DATE:{DateTime.UtcNow.Year}0517", birthday);
        Assert.DoesNotContain("19870517", text);
        Assert.DoesNotContain("1987-05", text);
        Assert.DoesNotContain("19900801", text);
        Assert.DoesNotContain("1990-08", text);

        var yearlyComponent = Components(text).Single(component => component.Contains($"UID:date-{yearly}@framily"));
        Assert.Contains("RRULE:FREQ=YEARLY", yearlyComponent);
        Assert.Contains("DTSTART;VALUE=DATE:20200517", yearlyComponent);
        Assert.Contains("DTEND;VALUE=DATE:20200518", yearlyComponent);
        Assert.Contains("DESCRIPTION:Note\\, with\\; chars", yearlyComponent);
        var onceComponent = Components(text).Single(component => component.Contains($"UID:date-{once}@framily"));
        Assert.DoesNotContain(onceComponent, line => line.StartsWith("RRULE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_leap_day_birthday_repeats_on_the_last_day_of_February()
    {
        var (owner, _, member, _, _) = await CalendarSpace();
        await SetProfile(member, "2000-02-29");

        var text = await FeedText(await CreateFeed(owner));

        var birthday = Components(text).Single(component => component.Contains($"UID:birthday-{member.Id}@framily"));
        Assert.Contains("RRULE:FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=-1", birthday);
    }

    [Fact]
    public async Task All_day_events_use_date_values_in_the_event_time_zone()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var id = await CreateEvent(owner, spaceId, "Festival day", new DateTimeOffset(DateTime.UtcNow.Year + 1, 7, 10, 22, 30, 0, TimeSpan.Zero), allDay: true);
        await Rsvp(owner, spaceId, id, "Going");

        var text = await FeedText(await CreateFeed(owner));

        var component = Components(text).Single(item => item.Contains($"UID:event-{id}@framily"));
        Assert.Contains($"DTSTART;VALUE=DATE:{DateTime.UtcNow.Year + 1}0711", component);
        Assert.Contains($"DTEND;VALUE=DATE:{DateTime.UtcNow.Year + 1}0712", component);
    }

    [Fact]
    public async Task Long_titles_with_emoji_are_folded_at_75_octets_and_unfold_to_the_original()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var title = string.Concat(Enumerable.Repeat("Party \U0001F389 ", 10)).Trim();
        var id = await CreateEvent(owner, spaceId, title, DateTimeOffset.UtcNow.AddDays(2));
        await Rsvp(owner, spaceId, id, "Going");

        var text = await FeedText(await CreateFeed(owner));

        Assert.All(text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        Assert.Contains(text.Split("\r\n"), line => line.StartsWith(' '));
        Assert.Contains($"SUMMARY:{title}", Unfold(text));
    }

    [Fact]
    public async Task Events_a_user_was_removed_from_and_deleted_events_disappear_from_the_feed()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        var excluded = await CreateEvent(owner, spaceId, "Excluded", DateTimeOffset.UtcNow.AddDays(2));
        var deleted = await CreateEvent(owner, spaceId, "Deleted", DateTimeOffset.UtcNow.AddDays(2));
        await Rsvp(member, spaceId, excluded, "Going");
        await Rsvp(member, spaceId, deleted, "Going");
        var url = await CreateFeed(member);
        Assert.Equal(2, Uids(await FeedText(url)).Count);

        await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/events/{excluded}/attendees/{member.Id}");
        await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/events/{deleted}");

        Assert.Empty(Uids(await FeedText(url)));
    }

    [Fact]
    public async Task A_feed_never_contains_other_peoples_private_spaces_and_a_removed_member_loses_the_space()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        var ownersPrivate = await CreateSpace(owner, "Personal", "Mine");
        await CreateDate(owner, ownersPrivate, DateBody("Owner secret date", "2020-03-03"));
        await CreateDate(owner, spaceId, DateBody("Shared date", "2020-04-04"));
        var url = await CreateFeed(member);

        var before = await FeedText(url);
        Assert.Contains("SUMMARY:Shared date", before);
        Assert.DoesNotContain("Owner secret date", before);

        await RemoveFromSpace(owner, spaceId, member);

        Assert.DoesNotContain("Shared date", await FeedText(url));
    }

    [Fact]
    public async Task Turning_off_a_module_removes_its_items_from_the_feed()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var id = await CreateEvent(owner, spaceId, "Barbecue", DateTimeOffset.UtcNow.AddDays(2));
        await Rsvp(owner, spaceId, id, "Going");
        await CreateDate(owner, spaceId, DateBody("Our date"));
        var url = await CreateFeed(owner);
        Assert.Equal(2, Uids(await FeedText(url)).Count);

        await SetModule(owner, spaceId, "events", false);
        Assert.Equal([$"date-"], Uids(await FeedText(url)).Select(uid => uid[..5]));

        await SetModule(owner, spaceId, "calendar", false);
        Assert.Empty(Uids(await FeedText(url)));
    }

    [Fact]
    public async Task Rotating_the_link_stops_the_old_token_and_the_new_one_works()
    {
        var user = await NewUser();
        var first = await CreateFeed(user);
        Assert.Equal(HttpStatusCode.OK, (await FetchFeed(first)).StatusCode);

        var second = await CreateFeed(user);

        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.NotFound, (await FetchFeed(first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FetchFeed(second)).StatusCode);
        Assert.Equal(1, await WithDb(db => db.CalendarFeeds.CountAsync(feed => feed.UserId == user.Id)));
        var row = await WithDb(db => db.CalendarFeeds.AsNoTracking().SingleAsync(feed => feed.UserId == user.Id));
        Assert.NotNull(row.RotatedAt);
        Assert.True(await AuditContains("calendar_feed.rotated", Guid.Empty) || await WithDb(db => db.AuditEntries.AnyAsync(entry => entry.Action == "calendar_feed.rotated" && entry.ActorUserId == user.Id)));
    }

    [Fact]
    public async Task Revoking_the_feed_answers_404_for_the_old_link_and_can_be_repeated()
    {
        var user = await NewUser();
        var url = await CreateFeed(user);

        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.DeleteAsync("/api/me/calendar-feed")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await FetchFeed(url)).StatusCode);
        Assert.False((await user.Client.GetFromJsonAsync<JsonElement>("/api/me/calendar-feed")).GetProperty("enabled").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.DeleteAsync("/api/me/calendar-feed")).StatusCode);
        var again = await CreateFeed(user);
        Assert.NotEqual(url, again);
        Assert.Equal(HttpStatusCode.NotFound, (await FetchFeed(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FetchFeed(again)).StatusCode);
    }

    [Fact]
    public async Task Unknown_malformed_and_wrongly_cased_tokens_answer_the_same_bare_404()
    {
        var user = await NewUser();
        var url = await CreateFeed(user);
        var token = TokenOf(url);
        var anonymous = NewClient();

        var unknown = await anonymous.GetAsync($"/api/calendar/feed/{new string('A', 43)}.ics");
        var unknownText = await unknown.Content.ReadAsStringAsync();
        var responses = new List<HttpResponseMessage> { unknown };
        foreach (var path in new[] { $"/api/calendar/feed/{token.ToLowerInvariant()}.ics", "/api/calendar/feed/x.ics", $"/api/calendar/feed/{new string('z', 500)}.ics", $"/api/calendar/feed/{token}x.ics" })
        {
            responses.Add(await anonymous.GetAsync(path));
        }

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.All(responses, response => Assert.NotEqual("text/calendar", response.Content.Headers.ContentType?.MediaType));
        Assert.DoesNotContain("token", unknownText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BEGIN:VCALENDAR", unknownText);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/calendar/feed/{token}")).StatusCode);
    }

    [Fact]
    public async Task The_feed_does_not_depend_on_cookies_and_a_signed_in_session_gets_no_extra_data()
    {
        var user = await NewUser();
        var other = await NewUser();
        var url = await CreateFeed(user);

        var asOther = await FetchFeed(url, other.Client);
        var anonymous = await FetchFeed(url);

        Assert.Equal(HttpStatusCode.OK, asOther.StatusCode);
        Assert.Equal(await anonymous.Content.ReadAsStringAsync().ContinueWith(task => Uids(task.Result)), Uids(await asOther.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Deleting_the_account_removes_the_feed()
    {
        var user = await NewUser();
        var url = await CreateFeed(user);

        await DeleteAccount(user);

        Assert.Equal(HttpStatusCode.NotFound, (await FetchFeed(url)).StatusCode);
        Assert.Equal(0, await WithDb(db => db.CalendarFeeds.CountAsync()));
    }

    [Fact]
    public async Task The_feed_management_routes_need_a_session()
    {
        var anonymous = NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/me/calendar-feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/me/calendar-feed", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync("/api/me/calendar-feed")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/me/calendar")).StatusCode);
    }
}

public sealed class CalendarFeedRateLimitTests : CalendarTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Calendar:FeedRequestsPerMinute"] = "3" };

    [Fact]
    public async Task Feed_requests_are_rate_limited_per_ip_even_for_unknown_tokens()
    {
        var anonymous = NewClient();
        var path = $"/api/calendar/feed/{new string('B', 43)}.ics";

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            statuses.Add((await anonymous.GetAsync(path)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
    }
}
