using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Calendar;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class CalendarDatesTests : CalendarTestBase
{
    [Fact]
    public async Task A_member_creates_a_date_with_defaults_and_everyone_can_list_it()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();

        var created = await CreateDate(member, spaceId, DateBody(title: "  Moving day  ", date: "2022-09-01", kind: "Milestone"));

        Assert.Equal("Moving day", created.GetProperty("title").GetString());
        Assert.Equal("2022-09-01", created.GetProperty("date").GetString());
        Assert.Equal("Milestone", created.GetProperty("kind").GetString());
        Assert.True(created.GetProperty("repeatsYearly").GetBoolean());
        Assert.Equal(1, created.GetProperty("remindDaysBefore").GetInt32());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("notes").ValueKind);
        Assert.Equal(spaceId, created.GetProperty("spaceId").GetGuid());
        Assert.Equal(member.Id, created.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.False(created.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        Assert.True(created.GetProperty("canManage").GetBoolean());

        var listed = (await GetList(owner, spaceId)).Single();
        Assert.Equal(created.GetProperty("id").GetGuid(), listed.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Create_answers_201_with_a_location_header()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();

        var response = await owner.Client.PostAsJsonAsync(DatesUrl(spaceId), DateBody());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await Body(response)).GetProperty("id").GetGuid();
        Assert.EndsWith($"/api/spaces/{spaceId}/important-dates/{id}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task The_list_is_ordered_by_next_occurrence_with_finished_one_off_dates_last()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var inTenDays = Today.AddDays(10);
        var inThreeDays = Today.AddDays(3);
        await CreateDate(owner, spaceId, DateBody("Later", $"2000-{inTenDays:MM-dd}"));
        await CreateDate(owner, spaceId, DateBody("Sooner", $"2004-{inThreeDays:MM-dd}"));
        await CreateDate(owner, spaceId, DateBody("Over", "2010-01-01", "Custom", repeatsYearly: false));
        await CreateDate(owner, spaceId, DateBody("One-off ahead", Day(Today.AddDays(5)), "Custom", repeatsYearly: false));

        var titles = (await GetList(owner, spaceId)).Select(item => item.GetProperty("title").GetString()).ToList();

        Assert.Equal(["Sooner", "One-off ahead", "Later", "Over"], titles);
        var items = await GetList(owner, spaceId);
        Assert.Equal(Day(inThreeDays), items[0].GetProperty("nextOccurrence").GetString());
        Assert.Equal(JsonValueKind.Null, items[3].GetProperty("nextOccurrence").ValueKind);
    }

    [Fact]
    public async Task Only_the_creator_and_admins_can_edit_or_delete_a_date()
    {
        var (owner, admin, member, other, spaceId) = await CalendarSpace();
        var id = (await CreateDate(member, spaceId)).GetProperty("id").GetGuid();
        var url = DatesUrl(spaceId, $"/{id}");

        await AssertProblem(await other.Client.PutAsJsonAsync(url, DateBody("Hijacked")), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");

        var asOther = (await GetList(other, spaceId)).Single();
        Assert.False(asOther.GetProperty("canManage").GetBoolean());
        var asAdmin = (await GetList(admin, spaceId)).Single();
        Assert.True(asAdmin.GetProperty("canManage").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await member.Client.PutAsJsonAsync(url, DateBody("By creator"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.Client.PutAsJsonAsync(url, DateBody("By admin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PutAsJsonAsync(url, DateBody("By owner"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.Client.DeleteAsync(url)).StatusCode);
        Assert.Empty(await GetList(owner, spaceId));
    }

    [Fact]
    public async Task Update_replaces_every_field_and_delete_is_soft_and_final()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var id = (await CreateDate(owner, spaceId, DateBody(notes: "keep"))).GetProperty("id").GetGuid();
        var url = DatesUrl(spaceId, $"/{id}");

        var updated = await owner.Client.PutAsJsonAsync(url, DateBody("Renamed", "2019-02-14", "Custom", repeatsYearly: false, remindDaysBefore: 7));
        var body = await Body(updated);

        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("Renamed", body.GetProperty("title").GetString());
        Assert.Equal("2019-02-14", body.GetProperty("date").GetString());
        Assert.Equal("Custom", body.GetProperty("kind").GetString());
        Assert.False(body.GetProperty("repeatsYearly").GetBoolean());
        Assert.Equal(7, body.GetProperty("remindDaysBefore").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("notes").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync(url)).StatusCode);
        await AssertProblem(await owner.Client.DeleteAsync(url), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await owner.Client.PutAsJsonAsync(url, DateBody()), HttpStatusCode.NotFound, "not_found");
        var row = await WithDb(db => db.ImportantDates.IgnoreQueryFilters().AsNoTracking().SingleAsync(item => item.Id == id));
        Assert.NotNull(row.DeletedAt);
    }

    [Fact]
    public async Task Creating_updating_and_deleting_are_audited_without_personal_text()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var id = (await CreateDate(owner, spaceId)).GetProperty("id").GetGuid();
        await owner.Client.PutAsJsonAsync(DatesUrl(spaceId, $"/{id}"), DateBody("Edited"));
        await owner.Client.DeleteAsync(DatesUrl(spaceId, $"/{id}"));

        Assert.True(await AuditContains("date.created", spaceId));
        Assert.True(await AuditContains("date.updated", spaceId));
        Assert.True(await AuditContains("date.deleted", spaceId));
        var entries = await WithDb(db => db.AuditEntries.AsNoTracking().Where(entry => entry.SpaceId == spaceId && entry.Action.StartsWith("date.")).ToListAsync());
        Assert.All(entries, entry =>
        {
            Assert.Equal(owner.Id, entry.ActorUserId);
            Assert.Equal("ImportantDate", entry.TargetType);
            Assert.Equal(id.ToString(), entry.TargetId);
        });
    }

    [Theory]
    [InlineData("Anniversary")]
    [InlineData("milestone")]
    [InlineData("CUSTOM")]
    public async Task Kinds_are_case_insensitive_names(string kind)
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();

        var created = await CreateDate(owner, spaceId, DateBody(kind: kind));

        Assert.Equal(kind, created.GetProperty("kind").GetString(), ignoreCase: true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    public async Task Reminder_days_of_0_1_and_7_are_accepted(int days)
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();

        var created = await CreateDate(owner, spaceId, DateBody(remindDaysBefore: days));

        Assert.Equal(days, created.GetProperty("remindDaysBefore").GetInt32());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(30)]
    public async Task Other_reminder_days_are_rejected(int days)
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();

        await AssertProblem(await owner.Client.PostAsJsonAsync(DatesUrl(spaceId), DateBody(remindDaysBefore: days)), HttpStatusCode.BadRequest, "validation_failed", "remindDaysBefore");
    }

    [Fact]
    public async Task Validation_names_the_offending_field()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var url = DatesUrl(spaceId);

        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(title: "   ")), HttpStatusCode.BadRequest, "validation_failed", "title");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(title: new string('a', 81))), HttpStatusCode.BadRequest, "validation_failed", "title");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(date: "17-05-2020")), HttpStatusCode.BadRequest, "validation_failed", "date");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(date: "1899-12-31")), HttpStatusCode.BadRequest, "validation_failed", "date");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(date: Day(Today.AddYears(51)))), HttpStatusCode.BadRequest, "validation_failed", "date");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(kind: "Holiday")), HttpStatusCode.BadRequest, "validation_failed", "kind");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(notes: new string('n', 301))), HttpStatusCode.BadRequest, "validation_failed", "notes");
        await AssertProblem(await owner.Client.PostAsJsonAsync(url, DateBody(title: "bad\u0000title")), HttpStatusCode.BadRequest, "validation_failed", "title");
        Assert.Empty(await GetList(owner, spaceId));
    }

    [Fact]
    public async Task Boundary_lengths_and_dates_are_accepted()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();

        await CreateDate(owner, spaceId, DateBody(title: new string('t', 80), date: "1900-01-01", notes: new string('n', 300)));
        await CreateDate(owner, spaceId, DateBody(title: "Far away", date: Day(Today.AddYears(50))));

        Assert.Equal(2, (await GetList(owner, spaceId)).Count);
    }

    [Fact]
    public async Task A_space_holds_at_most_200_dates()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        await CreateDate(owner, spaceId);
        await WithDb(async db =>
        {
            for (var index = 0; index < CalendarRules.MaxDatesPerSpace - 1; index++)
            {
                db.ImportantDates.Add(new ImportantDate
                {
                    Id = Guid.NewGuid(),
                    SpaceId = spaceId,
                    CreatedById = owner.Id,
                    Title = $"Filler {index}",
                    Date = new DateOnly(2020, 1, 1),
                    RepeatsYearly = true,
                    CreatedAt = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        await AssertProblem(await owner.Client.PostAsJsonAsync(DatesUrl(spaceId), DateBody()), HttpStatusCode.Conflict, "limit_reached");
    }

    [Fact]
    public async Task Dates_of_one_space_are_not_visible_in_another_space_of_the_same_user()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        var secondSpace = await CreateSpace(owner, "Family", "Second");
        await CreateDate(owner, spaceId, DateBody("Only in first"));

        Assert.Empty(await GetList(owner, secondSpace));
        var id = (await GetList(owner, spaceId)).Single().GetProperty("id").GetGuid();
        await AssertProblem(await owner.Client.DeleteAsync(DatesUrl(secondSpace, $"/{id}")), HttpStatusCode.NotFound, "not_found");
        Assert.Single(await GetList(owner, spaceId));
    }

    [Fact]
    public async Task Couple_spaces_use_an_anniversary_as_just_another_kind()
    {
        var owner = await NewUser();
        var partner = await NewUser();
        var spaceId = await CreateSpace(owner, "Couple", "Us");
        await JoinSpace(owner, spaceId, partner);

        var created = await CreateDate(partner, spaceId, DateBody("Together since", "2018-06-02", "Anniversary"));

        Assert.Equal("Anniversary", created.GetProperty("kind").GetString());
        Assert.Single(await GetList(owner, spaceId));
    }

    [Fact]
    public async Task When_the_calendar_module_is_off_the_date_routes_answer_module_disabled()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await CreateDate(owner, spaceId);
        await SetModule(owner, spaceId, "calendar", false);

        await AssertProblem(await member.Client.GetAsync(DatesUrl(spaceId)), HttpStatusCode.NotFound, "module_disabled");
        await AssertProblem(await member.Client.PostAsJsonAsync(DatesUrl(spaceId), DateBody()), HttpStatusCode.NotFound, "module_disabled");

        await SetModule(owner, spaceId, "calendar", true);
        Assert.Single(await GetList(member, spaceId));
    }

    [Fact]
    public async Task Deleting_the_creators_account_keeps_the_date_and_anonymises_the_author()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await CreateDate(member, spaceId, DateBody("Kept date"));

        await DeleteAccount(member);

        var item = (await GetList(owner, spaceId)).Single();
        Assert.Equal("Kept date", item.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("createdBy").GetProperty("userId").ValueKind);
        Assert.True(item.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        Assert.True(item.GetProperty("canManage").GetBoolean());
    }

    [Fact]
    public async Task Removing_a_member_keeps_their_dates_and_marks_them_as_a_former_member()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await CreateDate(member, spaceId, DateBody("Stays"));

        await RemoveFromSpace(owner, spaceId, member);

        var item = (await GetList(owner, spaceId)).Single();
        Assert.True(item.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
    }

    [Fact]
    public async Task The_personal_data_export_lists_the_users_dates_and_feed_state_but_never_the_token()
    {
        var (_, _, member, other, spaceId) = await CalendarSpace();
        await CreateDate(member, spaceId, DateBody("Mine", notes: "private note"));
        await CreateDate(other, spaceId, DateBody("Not mine"));
        var url = await CreateFeed(member);
        var token = Path.GetFileNameWithoutExtension(new Uri(url).AbsolutePath);

        var response = await member.Client.GetAsync("/api/accounts/me/export");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var calendar = JsonDocument.Parse(text).RootElement.GetProperty("modules").GetProperty("Calendar");
        var dates = calendar.GetProperty("importantDates").EnumerateArray().ToList();
        Assert.Equal("Mine", Assert.Single(dates).GetProperty("title").GetString());
        Assert.Equal("private note", dates[0].GetProperty("notes").GetString());
        Assert.NotEqual(JsonValueKind.Null, calendar.GetProperty("feed").ValueKind);
        Assert.DoesNotContain(token, text);
        Assert.DoesNotContain(CalendarModule.HashToken(token), text);
    }

    private static async Task<List<JsonElement>> GetList(TestUser user, Guid spaceId)
    {
        var response = await user.Client.GetAsync(DatesUrl(spaceId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await Body(response)).GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToList();
    }
}
