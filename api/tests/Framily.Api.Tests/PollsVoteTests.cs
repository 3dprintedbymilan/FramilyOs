using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class PollsVoteTests : PollsTestBase
{
    [Fact]
    public async Task Single_polls_hold_one_choice_per_person_and_a_new_vote_replaces_the_old_one()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId);
        var (pizza, pasta, sushi) = (OptionId(poll, 0), OptionId(poll, 1), OptionId(poll, 2));
        var pollId = IdOf(poll);

        var first = await VoteOk(world.Member, world.SpaceId, pollId, pizza);
        Assert.Equal(1, Count(first, 0));
        Assert.True(first.GetProperty("options")[0].GetProperty("votedByMe").GetBoolean());
        Assert.Equal(new[] { pizza }, first.GetProperty("myOptionIds").EnumerateArray().Select(id => id.GetGuid()).ToArray());
        Assert.Equal(1, first.GetProperty("totalVoters").GetInt32());

        var replaced = await VoteOk(world.Member, world.SpaceId, pollId, sushi);
        Assert.Equal(0, Count(replaced, 0));
        Assert.Equal(1, Count(replaced, 2));
        Assert.Equal(new[] { sushi }, replaced.GetProperty("myOptionIds").EnumerateArray().Select(id => id.GetGuid()).ToArray());

        await VoteOk(world.Other, world.SpaceId, pollId, sushi);
        await VoteOk(world.Admin, world.SpaceId, pollId, pasta);
        var seenByOwner = await GetPoll(world.Owner, world.SpaceId, pollId);
        Assert.Equal(new[] { 0, 1, 2 }, new[] { Count(seenByOwner, 0), Count(seenByOwner, 1), Count(seenByOwner, 2) });
        Assert.Equal(3, seenByOwner.GetProperty("totalVoters").GetInt32());
        Assert.Empty(seenByOwner.GetProperty("myOptionIds").EnumerateArray());

        var rows = await WithDb(db => db.PollVotes.AsNoTracking().Where(vote => vote.PollId == pollId).ToListAsync());
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(vote => vote.UserId).Distinct().Count());
    }

    [Fact]
    public async Task Multiple_polls_take_several_options_and_replace_the_whole_set()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody(kind: "Multiple"));
        var (a, b, c) = (OptionId(poll, 0), OptionId(poll, 1), OptionId(poll, 2));
        var pollId = IdOf(poll);

        var view = await VoteOk(world.Member, world.SpaceId, pollId, a, c);
        Assert.Equal(new[] { 1, 0, 1 }, new[] { Count(view, 0), Count(view, 1), Count(view, 2) });
        Assert.Equal(1, view.GetProperty("totalVoters").GetInt32());

        view = await VoteOk(world.Member, world.SpaceId, pollId, b, c);
        Assert.Equal(new[] { 0, 1, 1 }, new[] { Count(view, 0), Count(view, 1), Count(view, 2) });
        Assert.Equal(2, view.GetProperty("myOptionIds").GetArrayLength());

        await VoteOk(world.Other, world.SpaceId, pollId, c);
        view = await VoteOk(world.Member, world.SpaceId, pollId, a, b, c);
        Assert.Equal(new[] { 1, 1, 2 }, new[] { Count(view, 0), Count(view, 1), Count(view, 2) });
        Assert.Equal(2, view.GetProperty("totalVoters").GetInt32());
    }

    [Fact]
    public async Task Invalid_votes_are_rejected_and_leave_the_existing_vote_untouched()
    {
        var world = await GroupSpace();
        var single = await CreatePoll(world.Owner, world.SpaceId);
        var multiple = await CreatePoll(world.Owner, world.SpaceId, PollBody(kind: "Multiple"));
        var otherPoll = await CreatePoll(world.Owner, world.SpaceId);
        var voteUrl = Url(world.SpaceId, $"/polls/{IdOf(single)}/vote");
        await VoteOk(world.Member, world.SpaceId, IdOf(single), OptionId(single, 0));

        await AssertProblem(await Vote(world.Member, world.SpaceId, IdOf(single), OptionId(single, 1), OptionId(single, 2)), HttpStatusCode.BadRequest, "validation_failed", "optionIds");
        await AssertProblem(await Vote(world.Member, world.SpaceId, IdOf(single)), HttpStatusCode.BadRequest, "validation_failed", "optionIds");
        await AssertProblem(await Vote(world.Member, world.SpaceId, IdOf(single), Guid.NewGuid()), HttpStatusCode.BadRequest, "invalid_option", "optionIds");
        await AssertProblem(await Vote(world.Member, world.SpaceId, IdOf(single), OptionId(otherPoll, 0)), HttpStatusCode.BadRequest, "invalid_option", "optionIds");
        await AssertProblem(await Vote(world.Member, world.SpaceId, IdOf(multiple), OptionId(multiple, 0), Guid.NewGuid()), HttpStatusCode.BadRequest, "invalid_option", "optionIds");
        await AssertProblem(await Vote(world.Member, world.SpaceId, IdOf(multiple), OptionId(multiple, 0), OptionId(multiple, 0)), HttpStatusCode.BadRequest, "validation_failed", "optionIds");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, voteUrl, new { optionIds = new[] { "not-a-guid" } }), HttpStatusCode.BadRequest, "invalid_option", "optionIds");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, voteUrl, new { optionIds = Enumerable.Repeat(Guid.NewGuid().ToString(), 13).ToArray() }), HttpStatusCode.BadRequest, "validation_failed", "optionIds");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, voteUrl, new { }), HttpStatusCode.BadRequest, "validation_failed", "optionIds");
        Assert.Equal(HttpStatusCode.NotFound, (await Vote(world.Member, world.SpaceId, Guid.NewGuid(), Guid.NewGuid())).StatusCode);

        var still = await GetPoll(world.Member, world.SpaceId, IdOf(single));
        Assert.Equal(1, Count(still, 0));
        Assert.Equal(1, still.GetProperty("myOptionIds").GetArrayLength());
        Assert.Equal(0, (await GetPoll(world.Member, world.SpaceId, IdOf(multiple))).GetProperty("totalVoters").GetInt32());
    }

    [Fact]
    public async Task Clearing_a_vote_removes_only_the_callers_votes_and_is_idempotent()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody(kind: "Multiple"));
        var pollId = IdOf(poll);
        await VoteOk(world.Member, world.SpaceId, pollId, OptionId(poll, 0), OptionId(poll, 1));
        await VoteOk(world.Other, world.SpaceId, pollId, OptionId(poll, 0));

        var cleared = await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/polls/{pollId}/vote"));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var view = await Body(cleared);
        Assert.Equal(new[] { 1, 0, 0 }, new[] { Count(view, 0), Count(view, 1), Count(view, 2) });
        Assert.Equal(1, view.GetProperty("totalVoters").GetInt32());
        Assert.Empty(view.GetProperty("myOptionIds").EnumerateArray());

        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/polls/{pollId}/vote"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/polls/{Guid.NewGuid()}/vote"))).StatusCode);
    }

    [Fact]
    public async Task Voters_are_listed_for_open_polls_in_vote_order_and_results_are_visible_before_voting()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId);
        var pollId = IdOf(poll);
        await VoteOk(world.Admin, world.SpaceId, pollId, OptionId(poll, 1));
        await VoteOk(world.Member, world.SpaceId, pollId, OptionId(poll, 1));
        await VoteOk(world.Owner, world.SpaceId, pollId, OptionId(poll, 2));

        var seen = await GetPoll(world.Other, world.SpaceId, pollId);
        Assert.Equal(new[] { 0, 2, 1 }, new[] { Count(seen, 0), Count(seen, 1), Count(seen, 2) });
        Assert.Equal(3, seen.GetProperty("totalVoters").GetInt32());
        Assert.Equal(new[] { world.Admin.Id, world.Member.Id }, VoterIds(seen, 1));
        Assert.Equal(new[] { world.Owner.Id }, VoterIds(seen, 2));
        Assert.Empty(VoterIds(seen, 0));
        Assert.All(seen.GetProperty("options")[1].GetProperty("voters").EnumerateArray(), voter => Assert.False(voter.GetProperty("isFormerMember").GetBoolean()));

        var listed = (await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/polls")))).Single(item => IdOf(item) == pollId);
        Assert.Equal(new[] { world.Admin.Id, world.Member.Id }, VoterIds(listed, 1));
        Assert.Equal(3, listed.GetProperty("totalVoters").GetInt32());
    }

    [Fact]
    public async Task At_most_fifty_voters_are_listed_per_option_while_the_count_stays_exact()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody(kind: "Multiple"));
        var pollId = IdOf(poll);
        var optionId = OptionId(poll, 0);
        var now = DateTimeOffset.UtcNow;
        var voters = new List<TestUser>();
        for (var index = 0; index < 52; index++)
        {
            voters.Add(await NewUser());
        }

        await WithDb(async db =>
        {
            db.PollVotes.AddRange(voters.Select((user, index) => new Framily.Api.Modules.Polls.PollVote
            {
                Id = Guid.NewGuid(), PollId = pollId, OptionId = optionId, UserId = user.Id, CreatedAt = now.AddSeconds(index),
            }));
            await db.SaveChangesAsync();
            return 0;
        });

        var view = await GetPoll(world.Owner, world.SpaceId, pollId);
        Assert.Equal(52, Count(view, 0));
        Assert.Equal(52, view.GetProperty("totalVoters").GetInt32());
        var listed = VoterIds(view, 0);
        Assert.Equal(50, listed.Count);
        Assert.Equal(voters.Take(50).Select(user => user.Id).ToList(), listed);
    }

    [Fact]
    public async Task Anonymous_polls_show_counts_and_my_own_choice_but_never_who_voted_for_what()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody(anonymous: true));
        var pollId = IdOf(poll);
        await VoteOk(world.Member, world.SpaceId, pollId, OptionId(poll, 0));
        await VoteOk(world.Other, world.SpaceId, pollId, OptionId(poll, 2));
        await VoteOk(world.Admin, world.SpaceId, pollId, OptionId(poll, 2));

        var voterIds = new[] { world.Member.Id, world.Other.Id, world.Admin.Id };
        foreach (var viewer in new[] { world.Owner, world.Admin, world.Member, world.Other })
        {
            var single = await GetPoll(viewer, world.SpaceId, pollId);
            var listed = (await Items(await viewer.Client.GetAsync(Url(world.SpaceId, "/polls")))).Single(item => IdOf(item) == pollId);
            foreach (var view in new[] { single, listed })
            {
                Assert.True(view.GetProperty("anonymous").GetBoolean());
                Assert.Equal(new[] { 1, 0, 2 }, new[] { Count(view, 0), Count(view, 1), Count(view, 2) });
                Assert.Equal(3, view.GetProperty("totalVoters").GetInt32());
                Assert.All(view.GetProperty("options").EnumerateArray(), option => Assert.Empty(option.GetProperty("voters").EnumerateArray()));
                var text = view.GetRawText();
                foreach (var voter in voterIds.Where(id => id != viewer.Id))
                {
                    Assert.DoesNotContain(voter.ToString(), text, StringComparison.OrdinalIgnoreCase);
                }

                Assert.True(view.GetProperty("myOptionIds").GetArrayLength() <= 1);
            }
        }

        var mine = await GetPoll(world.Member, world.SpaceId, pollId);
        Assert.Equal(new[] { OptionId(poll, 0) }, mine.GetProperty("myOptionIds").EnumerateArray().Select(id => id.GetGuid()).ToArray());
        Assert.True(mine.GetProperty("options")[0].GetProperty("votedByMe").GetBoolean());
        Assert.False(mine.GetProperty("options")[2].GetProperty("votedByMe").GetBoolean());
        Assert.Equal(new[] { OptionId(poll, 0), OptionId(poll, 1), OptionId(poll, 2) }, mine.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("id").GetGuid()).ToArray());

        var notifications = await WithDb(db => db.Notifications.AsNoTracking().Where(row => row.Type.StartsWith("poll") && row.Type != "poll.created" && row.SpaceId == world.SpaceId).CountAsync());
        Assert.Equal(0, notifications);
        var audits = await WithDb(db => db.AuditEntries.AsNoTracking().Where(entry => entry.SpaceId == world.SpaceId && entry.Action.StartsWith("poll.")).Select(entry => entry.Action).ToListAsync());
        Assert.DoesNotContain(audits, action => action.Contains("vote", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Option_order_never_depends_on_the_votes_so_ordering_cannot_leak_anonymous_choices()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody("Order?", Texts("Zeta", "Alpha", "Mid"), anonymous: true));
        var expected = new[] { OptionId(poll, 0), OptionId(poll, 1), OptionId(poll, 2) };
        await VoteOk(world.Member, world.SpaceId, IdOf(poll), expected[2]);
        await VoteOk(world.Other, world.SpaceId, IdOf(poll), expected[2]);
        await VoteOk(world.Admin, world.SpaceId, IdOf(poll), expected[1]);

        var view = await GetPoll(world.Owner, world.SpaceId, IdOf(poll));
        Assert.Equal(expected, view.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("id").GetGuid()).ToArray());
        Assert.Equal(new[] { "Zeta", "Alpha", "Mid" }, view.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).ToArray());
    }

    [Fact]
    public async Task A_closed_poll_rejects_votes_and_clears_but_still_shows_results()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId);
        var pollId = IdOf(poll);
        await VoteOk(world.Member, world.SpaceId, pollId, OptionId(poll, 0));
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.Client.PostAsync(Url(world.SpaceId, $"/polls/{pollId}/close"), null)).StatusCode);

        await AssertProblem(await Vote(world.Other, world.SpaceId, pollId, OptionId(poll, 1)), HttpStatusCode.Conflict, "poll_closed");
        await AssertProblem(await Vote(world.Member, world.SpaceId, pollId, OptionId(poll, 1)), HttpStatusCode.Conflict, "poll_closed");
        await AssertProblem(await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/polls/{pollId}/vote")), HttpStatusCode.Conflict, "poll_closed");

        var view = await GetPoll(world.Other, world.SpaceId, pollId);
        Assert.True(view.GetProperty("isClosed").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("closedAt").ValueKind);
        Assert.Equal(1, Count(view, 0));
        Assert.Equal(1, view.GetProperty("totalVoters").GetInt32());
    }

    [Fact]
    public async Task A_poll_closes_by_itself_when_closesAt_passes_according_to_the_clock_and_reopen_clears_it()
    {
        var world = await GroupSpace();
        var closesAt = DateTimeOffset.UtcNow.AddHours(2);
        var poll = await CreatePoll(world.Owner, world.SpaceId, PollBody(closesAt: closesAt));
        var pollId = IdOf(poll);
        await VoteOk(world.Member, world.SpaceId, pollId, OptionId(poll, 0));
        Assert.False((await GetPoll(world.Member, world.SpaceId, pollId)).GetProperty("isClosed").GetBoolean());
        Assert.Single(await Items(await world.Member.Client.GetAsync(Url(world.SpaceId, "/polls?status=open"))));

        Factory.Clock.Offset = TimeSpan.FromHours(3);
        var expired = await GetPoll(world.Member, world.SpaceId, pollId);
        Assert.True(expired.GetProperty("isClosed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, expired.GetProperty("closedAt").ValueKind);
        await AssertProblem(await Vote(world.Other, world.SpaceId, pollId, OptionId(poll, 1)), HttpStatusCode.Conflict, "poll_closed");
        await AssertProblem(await world.Member.Client.DeleteAsync(Url(world.SpaceId, $"/polls/{pollId}/vote")), HttpStatusCode.Conflict, "poll_closed");
        Assert.Empty(await Items(await world.Member.Client.GetAsync(Url(world.SpaceId, "/polls?status=open"))));
        Assert.Single(await Items(await world.Member.Client.GetAsync(Url(world.SpaceId, "/polls?status=closed"))));

        var reopened = await Body(await world.Owner.Client.PostAsync(Url(world.SpaceId, $"/polls/{pollId}/reopen"), null));
        Assert.False(reopened.GetProperty("isClosed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("closesAt").ValueKind);
        var late = await VoteOk(world.Other, world.SpaceId, pollId, OptionId(poll, 1));
        Assert.Equal(2, late.GetProperty("totalVoters").GetInt32());
    }

    [Fact]
    public async Task Parallel_votes_by_the_same_person_leave_one_consistent_set()
    {
        var world = await GroupSpace();
        var single = await CreatePoll(world.Owner, world.SpaceId);
        var multiple = await CreatePoll(world.Owner, world.SpaceId, PollBody(kind: "Multiple", options: Texts("A", "B", "C", "D")));

        var singleTasks = Enumerable.Range(0, 24)
            .Select(index => Vote(world.Member, world.SpaceId, IdOf(single), OptionId(single, index % 3)))
            .ToList();
        var multipleTasks = Enumerable.Range(0, 24)
            .Select(index => index % 2 == 0
                ? Vote(world.Member, world.SpaceId, IdOf(multiple), OptionId(multiple, 0), OptionId(multiple, 1))
                : Vote(world.Member, world.SpaceId, IdOf(multiple), OptionId(multiple, 2), OptionId(multiple, 3)))
            .ToList();
        var responses = await Task.WhenAll(singleTasks.Concat(multipleTasks));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));

        var singleVotes = await WithDb(db => db.PollVotes.AsNoTracking().Where(vote => vote.PollId == IdOf(single)).ToListAsync());
        Assert.Single(singleVotes);
        var multipleVotes = await WithDb(db => db.PollVotes.AsNoTracking().Where(vote => vote.PollId == IdOf(multiple)).Select(vote => vote.OptionId).ToListAsync());
        Assert.Equal(2, multipleVotes.Count);
        Assert.Equal(2, multipleVotes.Distinct().Count());
        var pair = multipleVotes.ToHashSet();
        Assert.True(
            pair.SetEquals([OptionId(multiple, 0), OptionId(multiple, 1)]) || pair.SetEquals([OptionId(multiple, 2), OptionId(multiple, 3)]),
            "the stored votes must be exactly one of the two submitted sets");

        var view = await GetPoll(world.Member, world.SpaceId, IdOf(single));
        Assert.Equal(1, view.GetProperty("totalVoters").GetInt32());
        Assert.Equal(1, new[] { Count(view, 0), Count(view, 1), Count(view, 2) }.Sum());
    }

    [Fact]
    public async Task Parallel_votes_by_different_people_are_all_counted()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId);
        var voters = new[] { world.Owner, world.Admin, world.Member, world.Other };
        var responses = await Task.WhenAll(voters.Select(voter => Vote(voter, world.SpaceId, IdOf(poll), OptionId(poll, 1))));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        var view = await GetPoll(world.Owner, world.SpaceId, IdOf(poll));
        Assert.Equal(4, Count(view, 1));
        Assert.Equal(4, view.GetProperty("totalVoters").GetInt32());
    }

    [Fact]
    public async Task The_database_refuses_a_second_vote_for_the_same_poll_option_and_user()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Owner, world.SpaceId);
        await VoteOk(world.Member, world.SpaceId, IdOf(poll), OptionId(poll, 0));
        await Assert.ThrowsAsync<DbUpdateException>(() => WithDb(async db =>
        {
            db.PollVotes.Add(new Framily.Api.Modules.Polls.PollVote
            {
                Id = Guid.NewGuid(), PollId = IdOf(poll), OptionId = OptionId(poll, 0), UserId = world.Member.Id, CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return 0;
        }));
    }
}
