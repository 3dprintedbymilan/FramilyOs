using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Events;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CoupleDateNightTests : CoupleTestBase
{
    private static string IdeaUrl(Guid spaceId, Guid ideaId, string suffix = "") => CoupleUrl(spaceId, $"/date-nights/{ideaId}{suffix}");

    private static object PlanBody(int days = 4, string zone = "Europe/Brussels", int? minutes = null) =>
        new { startsAt = DateTimeOffset.UtcNow.AddDays(days), timeZone = zone, durationMinutes = minutes };

    private static async Task<JsonElement> Plan(TestUser user, Guid spaceId, Guid ideaId, object? body = null)
    {
        var response = await user.Client.PostAsJsonAsync(IdeaUrl(spaceId, ideaId, "/plan"), body ?? PlanBody());
        return await JsonOf(response);
    }

    [Fact]
    public async Task Ideas_are_created_edited_listed_and_deleted_by_either_partner_with_the_documented_shape()
    {
        var world = await CoupleSpace();

        var idea = await AddIdea(world.First, world.SpaceId, "Picnic");
        Assert.Equal("Picnic", idea.GetProperty("title").GetString());
        Assert.Equal("Bring a blanket", idea.GetProperty("notes").GetString());
        Assert.Equal("Park", idea.GetProperty("location").GetString());
        Assert.Equal(2500, idea.GetProperty("estimatedCostCents").GetInt64());
        Assert.Equal("Idea", idea.GetProperty("status").GetString());
        Assert.Equal("EUR", idea.GetProperty("currency").GetString());
        Assert.Equal(JsonValueKind.Null, idea.GetProperty("plannedFor").ValueKind);
        Assert.Equal(JsonValueKind.Null, idea.GetProperty("eventId").ValueKind);
        Assert.Equal(JsonValueKind.Null, idea.GetProperty("rating").ValueKind);
        Assert.Equal(world.First.Id, idea.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(world.SpaceId, idea.GetProperty("spaceId").GetGuid());

        var edit = await world.Second.Client.PutAsJsonAsync(IdeaUrl(world.SpaceId, IdOf(idea)), new { title = "Beach picnic", notes = (string?)null, location = "Beach", estimatedCostCents = (long?)null });
        var edited = await JsonOf(edit);
        Assert.Equal("Beach picnic", edited.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("notes").ValueKind);
        Assert.Equal(JsonValueKind.Null, edited.GetProperty("estimatedCostCents").ValueKind);

        await AddIdea(world.Second, world.SpaceId, "Cinema");
        var listed = await GetOk(world.First, CoupleUrl(world.SpaceId, "/date-nights"));
        Assert.Equal(["Cinema", "Beach picnic"], listed.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("title").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.DeleteAsync(IdeaUrl(world.SpaceId, IdOf(idea)))).StatusCode);
        await AssertProblem(await world.First.Client.GetAsync(IdeaUrl(world.SpaceId, IdOf(idea))), HttpStatusCode.NotFound, "not_found");
        Assert.True(await AuditContains("couple.datenight.created", world.SpaceId));
        Assert.True(await AuditContains("couple.datenight.updated", world.SpaceId));
        Assert.True(await AuditContains("couple.datenight.deleted", world.SpaceId));
    }

    [Theory]
    [InlineData("", null, null, "title")]
    [InlineData("T", null, -1L, "estimatedCostCents")]
    [InlineData("T", null, 999999999999999L, "estimatedCostCents")]
    public async Task Invalid_ideas_name_the_offending_field(string title, string? notes, long? cost, string field)
    {
        var world = await CoupleSpace();

        var response = await world.First.Client.PostAsJsonAsync(CoupleUrl(world.SpaceId, "/date-nights"), new { title, notes, estimatedCostCents = cost });

        await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
    }

    [Fact]
    public async Task Random_returns_an_idea_or_204_when_there_is_none_left()
    {
        var world = await CoupleSpace();
        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/date-nights/random"))).StatusCode);

        var idea = await AddIdea(world.First, world.SpaceId);
        var random = await GetOk(world.Second, CoupleUrl(world.SpaceId, "/date-nights/random"));
        Assert.Equal(IdOf(idea), IdOf(random));

        await Plan(world.First, world.SpaceId, IdOf(idea));
        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/date-nights/random"))).StatusCode);
    }

    [Fact]
    public async Task Planning_creates_a_normal_event_where_both_partners_go_and_links_it()
    {
        var world = await CoupleSpace();
        var idea = await AddIdea(world.First, world.SpaceId, "Dinner");

        var planned = await Plan(world.First, world.SpaceId, IdOf(idea), PlanBody(5, "Europe/Brussels", 90));

        Assert.Equal("Planned", planned.GetProperty("status").GetString());
        var eventId = planned.GetProperty("eventId").GetGuid();
        Assert.NotEqual(JsonValueKind.Null, planned.GetProperty("plannedFor").ValueKind);
        var evt = await GetOk(world.Second, Url(world.SpaceId, $"/events/{eventId}"));
        Assert.Equal("Dinner", evt.GetProperty("title").GetString());
        Assert.Equal("Europe/Brussels", evt.GetProperty("timeZone").GetString());
        Assert.Equal("Park", evt.GetProperty("location").GetString());
        var row = await WithDb(db => db.Events.AsNoTracking().SingleAsync(item => item.Id == eventId));
        Assert.Equal(TimeSpan.FromMinutes(90), row.EndsAt - row.StartsAt);
        Assert.Equal(world.First.Id, row.CreatedById);
        var rsvps = await WithDb(db => db.EventRsvps.AsNoTracking().Where(rsvp => rsvp.EventId == eventId).ToListAsync());
        Assert.Equal(new[] { world.First.Id, world.Second.Id }.Order(), rsvps.Select(rsvp => rsvp.UserId).Order());
        Assert.All(rsvps, rsvp => Assert.Equal(RsvpStatus.Going, rsvp.Status));

        var range = $"from={Day(Today)}&to={Day(Today.AddDays(10))}";
        var calendar = (await GetOk(world.Second, Url(world.SpaceId, "/calendar?" + range))).GetProperty("items").EnumerateArray();
        Assert.Contains(calendar, item => item.GetProperty("type").GetString() == "event" && item.GetProperty("id").GetGuid() == eventId);
        Assert.Single(await WithDb(db => db.Notifications.AsNoTracking().Where(note => note.Type == "event.invited" && note.UserId == world.Second.Id).ToListAsync()));
        Assert.True(await AuditContains("couple.datenight.planned", world.SpaceId));
    }

    [Fact]
    public async Task Planning_twice_or_after_done_is_a_conflict_and_bad_input_is_rejected()
    {
        var world = await CoupleSpace();
        var idea = await AddIdea(world.First, world.SpaceId);
        var url = IdeaUrl(world.SpaceId, IdOf(idea), "/plan");

        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, PlanBody(zone: "Mars/Olympus")), HttpStatusCode.BadRequest, "validation_failed", "timeZone");
        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, new { startsAt = DateTimeOffset.UtcNow.AddDays(-5), timeZone = "UTC" }), HttpStatusCode.BadRequest, "validation_failed", "startsAt");
        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, new { timeZone = "UTC" }), HttpStatusCode.BadRequest, "validation_failed", "startsAt");
        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, PlanBody(minutes: 5)), HttpStatusCode.BadRequest, "validation_failed", "durationMinutes");
        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, PlanBody(minutes: 5000)), HttpStatusCode.BadRequest, "validation_failed", "durationMinutes");

        await Plan(world.First, world.SpaceId, IdOf(idea));
        await AssertProblem(await world.Second.Client.PostAsJsonAsync(url, PlanBody()), HttpStatusCode.Conflict, "already_planned");

        await world.First.Client.PostAsJsonAsync(IdeaUrl(world.SpaceId, IdOf(idea), "/done"), new { rating = 5 });
        await AssertProblem(await world.Second.Client.PostAsJsonAsync(url, PlanBody()), HttpStatusCode.Conflict, "already_done");
        Assert.Equal(1, await WithDb(db => db.Events.CountAsync(item => item.SpaceId == world.SpaceId)));
    }

    [Fact]
    public async Task Planning_needs_the_events_module()
    {
        var world = await CoupleSpace();
        var idea = await AddIdea(world.First, world.SpaceId);
        await SetModule(world.First, world.SpaceId, "events", false);

        var response = await world.First.Client.PostAsJsonAsync(IdeaUrl(world.SpaceId, IdOf(idea), "/plan"), PlanBody());

        await AssertProblem(response, HttpStatusCode.NotFound, "module_disabled");
        Assert.Equal("Idea", (await GetOk(world.First, IdeaUrl(world.SpaceId, IdOf(idea)))).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Deleting_the_linked_event_turns_the_date_night_back_into_an_idea_that_can_be_planned_again()
    {
        var world = await CoupleSpace();
        var idea = await AddIdea(world.First, world.SpaceId);
        var planned = await Plan(world.First, world.SpaceId, IdOf(idea));
        var eventId = planned.GetProperty("eventId").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await world.First.Client.DeleteAsync(Url(world.SpaceId, $"/events/{eventId}"))).StatusCode);

        var reverted = await GetOk(world.First, IdeaUrl(world.SpaceId, IdOf(idea)));
        Assert.Equal("Idea", reverted.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, reverted.GetProperty("eventId").ValueKind);
        Assert.Equal(JsonValueKind.Null, reverted.GetProperty("plannedFor").ValueKind);
        var filtered = await GetOk(world.First, CoupleUrl(world.SpaceId, "/date-nights?status=Idea"));
        Assert.Single(filtered.GetProperty("items").EnumerateArray());
        Assert.Empty((await GetOk(world.First, CoupleUrl(world.SpaceId, "/date-nights?status=Planned"))).GetProperty("items").EnumerateArray());
        Assert.Equal(IdOf(idea), IdOf(await GetOk(world.First, CoupleUrl(world.SpaceId, "/date-nights/random"))));

        var again = await Plan(world.Second, world.SpaceId, IdOf(idea));
        Assert.Equal("Planned", again.GetProperty("status").GetString());
        Assert.NotEqual(eventId, again.GetProperty("eventId").GetGuid());
    }

    [Fact]
    public async Task Marking_done_records_the_rating_and_a_second_time_is_a_conflict()
    {
        var world = await CoupleSpace();
        var idea = await AddIdea(world.First, world.SpaceId);
        var url = IdeaUrl(world.SpaceId, IdOf(idea), "/done");

        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, new { rating = 6 }), HttpStatusCode.BadRequest, "validation_failed", "rating");
        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, new { rating = 0 }), HttpStatusCode.BadRequest, "validation_failed", "rating");

        var done = await JsonOf(await world.Second.Client.PostAsJsonAsync(url, new { rating = 4 }));
        Assert.Equal("Done", done.GetProperty("status").GetString());
        Assert.Equal(4, done.GetProperty("rating").GetInt32());
        await AssertProblem(await world.First.Client.PostAsJsonAsync(url, new { rating = 3 }), HttpStatusCode.Conflict, "already_done");

        var unrated = await AddIdea(world.First, world.SpaceId, "Walk");
        var withoutRating = await JsonOf(await world.First.Client.PostAsJsonAsync(IdeaUrl(world.SpaceId, IdOf(unrated), "/done"), new { }));
        Assert.Equal(JsonValueKind.Null, withoutRating.GetProperty("rating").ValueKind);
        Assert.Equal(2, (await GetOk(world.First, CoupleUrl(world.SpaceId, "/date-nights?status=Done"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Bad_status_filters_are_rejected()
    {
        var world = await CoupleSpace();

        await AssertProblem(await world.First.Client.GetAsync(CoupleUrl(world.SpaceId, "/date-nights?status=Maybe")), HttpStatusCode.BadRequest, "validation_failed", "status");
    }

    [Fact]
    public async Task The_overview_gathers_everything_for_the_dashboard()
    {
        var world = await CoupleSpace("Our home");
        await Rename(world.Second, "Alex Partner");
        await SetInfo(world.First, world.SpaceId, Day(Today.AddDays(-93)), "Us");
        for (var index = 1; index <= 4; index++)
        {
            await AddEntry(world.First, world.SpaceId, $"Entry {index}", Day(Today.AddDays(-index)));
        }

        var idea = await AddIdea(world.First, world.SpaceId, "Dinner");
        await AddIdea(world.First, world.SpaceId, "Walk");
        var done = await AddIdea(world.Second, world.SpaceId, "Museum");
        await world.Second.Client.PostAsJsonAsync(IdeaUrl(world.SpaceId, IdOf(done), "/done"), new { rating = 5 });
        await Plan(world.First, world.SpaceId, IdOf(idea));
        await CreatedBody(world.First, Url(world.SpaceId, "/events"), EventPayload("Barbecue", 2));
        await AddNote(world.First, world.SpaceId, "Shared one", "S", "Shared");
        await AddNote(world.First, world.SpaceId, "Mine one", "M", "Mine");

        var overview = await GetOk(world.Second, CoupleUrl(world.SpaceId, "/overview"));

        Assert.Equal("Us", overview.GetProperty("info").GetProperty("nickname").GetString());
        Assert.Equal(93, overview.GetProperty("info").GetProperty("daysTogether").GetInt32());
        Assert.Equal(world.First.Id, overview.GetProperty("info").GetProperty("partner").GetProperty("userId").GetGuid());
        Assert.Equal(["Entry 1", "Entry 2", "Entry 3"], overview.GetProperty("recentTimeline").EnumerateArray().Select(item => item.GetProperty("title").GetString()));
        Assert.Equal(1, overview.GetProperty("dateNightIdeasCount").GetInt32());
        Assert.Equal("Dinner", overview.GetProperty("plannedDateNight").GetProperty("title").GetString());
        Assert.NotEqual(JsonValueKind.Null, overview.GetProperty("lastDateNightAt").ValueKind);
        Assert.Equal(1, overview.GetProperty("sharedNotesCount").GetInt32());

        var upcoming = overview.GetProperty("upcoming").EnumerateArray().ToList();
        Assert.InRange(upcoming.Count, 3, 5);
        Assert.Contains(upcoming, item => item.GetProperty("type").GetString() == "milestone" && item.GetProperty("title").GetString() == "100 days");
        Assert.Contains(upcoming, item => item.GetProperty("type").GetString() == "event" && item.GetProperty("title").GetString() == "Barbecue");
        Assert.Contains(upcoming, item => item.GetProperty("type").GetString() == "event" && item.GetProperty("title").GetString() == "Dinner");
        Assert.Equal(upcoming.Select(item => item.GetProperty("start").GetString()).Order(StringComparer.Ordinal), upcoming.Select(item => item.GetProperty("start").GetString()));
    }

    [Fact]
    public async Task An_empty_overview_has_zero_counts_and_nulls()
    {
        var world = await CoupleSpace();

        var overview = await GetOk(world.First, CoupleUrl(world.SpaceId, "/overview"));

        Assert.Empty(overview.GetProperty("upcoming").EnumerateArray());
        Assert.Empty(overview.GetProperty("recentTimeline").EnumerateArray());
        Assert.Equal(0, overview.GetProperty("dateNightIdeasCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("plannedDateNight").ValueKind);
        Assert.Equal(JsonValueKind.Null, overview.GetProperty("lastDateNightAt").ValueKind);
        Assert.Equal(0, overview.GetProperty("sharedNotesCount").GetInt32());
    }
}
