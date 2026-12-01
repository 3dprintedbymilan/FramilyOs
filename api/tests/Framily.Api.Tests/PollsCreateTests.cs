using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Framily.Api.Tests;

public sealed class PollsCreateTests : PollsTestBase
{
    [Fact]
    public async Task A_member_creates_a_poll_with_the_documented_shape_and_defaults()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody("  Pizza or pasta?  ", Texts(" Pizza ", "Pasta"), description: "  Friday  "));

        Assert.Equal("Pizza or pasta?", poll.GetProperty("question").GetString());
        Assert.Equal("Friday", poll.GetProperty("description").GetString());
        Assert.Equal("Single", poll.GetProperty("kind").GetString());
        Assert.Equal("Text", poll.GetProperty("optionType").GetString());
        Assert.False(poll.GetProperty("allowAddOptions").GetBoolean());
        Assert.False(poll.GetProperty("anonymous").GetBoolean());
        Assert.Equal(JsonValueKind.Null, poll.GetProperty("closesAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, poll.GetProperty("closedAt").ValueKind);
        Assert.False(poll.GetProperty("isClosed").GetBoolean());
        Assert.Equal(0, poll.GetProperty("totalVoters").GetInt32());
        Assert.Empty(poll.GetProperty("myOptionIds").EnumerateArray());
        Assert.True(poll.GetProperty("canManage").GetBoolean());
        Assert.Equal(world.Member.Id, poll.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(world.SpaceId, poll.GetProperty("spaceId").GetGuid());
        Assert.Equal(new[] { "Pizza", "Pasta" }, poll.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).ToArray());
        Assert.All(poll.GetProperty("options").EnumerateArray(), option =>
        {
            Assert.Equal(0, option.GetProperty("voteCount").GetInt32());
            Assert.False(option.GetProperty("votedByMe").GetBoolean());
            Assert.Equal(JsonValueKind.Null, option.GetProperty("date").ValueKind);
        });
        Assert.True(await AuditContains("poll.created", world.SpaceId));

        var asOther = await GetPoll(world.Other, world.SpaceId, IdOf(poll));
        Assert.False(asOther.GetProperty("canManage").GetBoolean());
        Assert.True((await GetPoll(world.Admin, world.SpaceId, IdOf(poll))).GetProperty("canManage").GetBoolean());
    }

    [Fact]
    public async Task Invalid_polls_are_rejected_with_400_and_name_the_field()
    {
        var world = await GroupSpace();
        var tooMany = Enumerable.Range(1, 13).Select(index => $"Option {index}").ToArray();
        var twelve = Enumerable.Range(1, 12).Select(index => $"Option {index}").ToArray();
        var future = DateTimeOffset.UtcNow.AddDays(2);
        var cases = new List<(string Label, Dictionary<string, object?> Body, string Field)>
        {
            ("no question", PollBody("  "), "question"),
            ("question too long", PollBody(new string('q', 201)), "question"),
            ("description too long", PollBody(description: new string('d', 501)), "description"),
            ("unknown kind", PollBody(kind: "Ranked"), "kind"),
            ("numeric kind", PollBody(kind: "1"), "kind"),
            ("unknown option type", PollBody(optionType: "Image"), "optionType"),
            ("one option", PollBody(options: Texts("Only")), "options"),
            ("no options", PollBody(options: []), "options"),
            ("13 options", PollBody(options: Texts(tooMany)), "options"),
            ("empty option text", PollBody(options: Texts("A", " ")), "options[1].text"),
            ("option text too long", PollBody(options: Texts("A", new string('x', 101))), "options[1].text"),
            ("duplicate options", PollBody(options: Texts("Pizza", " pizza ")), "options"),
            ("text poll without text", PollBody(options: Dates(DaysFromToday(3), DaysFromToday(4))), "options[0].text"),
            ("date poll without date", PollBody(optionType: "Date", options: Texts("a", "b")), "options[0].date"),
            ("date poll bad format", PollBody(optionType: "Date", options: Dates("2030-13-01", "2030-12-01")), "options[0].date"),
            ("date poll date in the past", PollBody(optionType: "Date", options: Dates(DaysFromToday(-5), DaysFromToday(3))), "options[0].date"),
            ("date poll before 2000", PollBody(optionType: "Date", options: Dates("1999-12-31", DaysFromToday(3))), "options[0].date"),
            ("date poll duplicate dates", PollBody(optionType: "Date", options: Dates(DaysFromToday(3), DaysFromToday(3))), "options"),
            ("closes in the past", PollBody(closesAt: DateTimeOffset.UtcNow.AddMinutes(-1)), "closesAt"),
            ("closes far in the future", PollBody(closesAt: DateTimeOffset.UtcNow.AddYears(50)), "closesAt"),
        };

        foreach (var (label, body, field) in cases)
        {
            var response = await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), body);
            try
            {
                await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
            }
            catch (Exception exception)
            {
                throw new Xunit.Sdk.XunitException($"{label}: {exception.Message}");
            }
        }

        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), PollBody(options: Texts(twelve), closesAt: future))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), PollBody(options: Texts("A", "B")))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), PollBody(question: new string('q', 200), description: new string('d', 500), options: Texts(new string('x', 100), "y")))).StatusCode);
        var yesterday = DaysFromToday(-1);
        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), PollBody(optionType: "Date", options: Dates(yesterday, DaysFromToday(40))))).StatusCode);
        Assert.Empty(await Items(await world.Member.Client.GetAsync(Url(world.SpaceId, "/polls?status=closed"))));
    }

    [Fact]
    public async Task Date_polls_return_the_dates_and_multiple_polls_accept_the_flags()
    {
        var world = await GroupSpace();
        var closes = DateTimeOffset.UtcNow.AddDays(5);
        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody(
            "Which day?", Dates(DaysFromToday(10), DaysFromToday(11), DaysFromToday(12)), "Multiple", "Date", allowAddOptions: true, anonymous: true, closesAt: closes));

        Assert.Equal("Date", poll.GetProperty("optionType").GetString());
        Assert.Equal("Multiple", poll.GetProperty("kind").GetString());
        Assert.True(poll.GetProperty("allowAddOptions").GetBoolean());
        Assert.True(poll.GetProperty("anonymous").GetBoolean());
        Assert.Equal(closes.ToUnixTimeSeconds(), poll.GetProperty("closesAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal(new[] { DaysFromToday(10), DaysFromToday(11), DaysFromToday(12) }, poll.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("date").GetString()).ToArray());
        Assert.All(poll.GetProperty("options").EnumerateArray(), option => Assert.Equal(JsonValueKind.Null, option.GetProperty("text").ValueKind));
    }

    [Fact]
    public async Task Creating_a_poll_notifies_every_other_member_once_and_never_the_creator()
    {
        var world = await GroupSpace();
        var departed = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, departed);
        Assert.Equal(HttpStatusCode.NoContent, (await departed.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);

        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody("Movie night?"));
        var pollId = IdOf(poll);

        foreach (var recipient in new[] { world.Owner, world.Admin, world.Other })
        {
            var row = (await NotificationRows(recipient.Id, world.SpaceId)).Single(notification => notification.Type == "poll.created");
            using var payload = JsonDocument.Parse(row.PayloadJson);
            Assert.Equal(pollId, payload.RootElement.GetProperty("pollId").GetGuid());
            Assert.Equal("Movie night?", payload.RootElement.GetProperty("question").GetString());
            Assert.Equal("Game night", payload.RootElement.GetProperty("spaceName").GetString());
            Assert.False(string.IsNullOrEmpty(payload.RootElement.GetProperty("createdBy").GetString()));
        }

        Assert.DoesNotContain(await NotificationRows(world.Member.Id, world.SpaceId), notification => notification.Type == "poll.created");
        Assert.DoesNotContain(await NotificationRows(departed.Id), notification => notification.Type == "poll.created");

        var list = await GetOk(world.Other, "/api/notifications");
        Assert.Contains(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("type").GetString() == "poll.created");
    }

    [Fact]
    public async Task Polls_are_only_reachable_for_members_and_only_while_the_module_is_enabled()
    {
        var world = await GroupSpace();
        var outsider = await NewUser();
        var poll = await CreatePoll(world.Member, world.SpaceId);

        await AssertNotFoundProblem(await outsider.Client.GetAsync(Url(world.SpaceId, "/polls")), "outsider list");
        await AssertNotFoundProblem(await outsider.Client.GetAsync(Url(world.SpaceId, $"/polls/{IdOf(poll)}")), "outsider get");
        await AssertNotFoundProblem(await outsider.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), PollBody()), "outsider create");
        await AssertNotFoundProblem(await Vote(outsider, world.SpaceId, IdOf(poll), OptionId(poll, 0)), "outsider vote");

        await SetModule(world.Owner, world.SpaceId, "polls", false);
        await AssertNotFoundProblem(await world.Owner.Client.GetAsync(Url(world.SpaceId, "/polls")), "disabled list", "module_disabled");
        await AssertNotFoundProblem(await Vote(world.Member, world.SpaceId, IdOf(poll), OptionId(poll, 0)), "disabled vote", "module_disabled");
        await AssertNotFoundProblem(await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/polls"), PollBody()), "disabled create", "module_disabled");

        await SetModule(world.Owner, world.SpaceId, "polls", true);
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.GetAsync(Url(world.SpaceId, $"/polls/{IdOf(poll)}"))).StatusCode);
    }
}
