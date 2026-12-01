using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class PollsQuotesAccountTests : PollsTestBase
{
    [Fact]
    public async Task Deleting_an_account_removes_votes_and_favorites_and_anonymises_what_the_person_created()
    {
        var world = await GroupSpace();
        const string memberName = "Zed Quincy";
        await Rename(world.Member, memberName);

        var ownPoll = await CreatePoll(world.Member, world.SpaceId, PollBody("Member poll?", kind: "Multiple"));
        var ownerPoll = await CreatePoll(world.Owner, world.SpaceId, PollBody("Owner poll?"));
        var anonymousPoll = await CreatePoll(world.Owner, world.SpaceId, PollBody("Secret poll?", anonymous: true));
        await VoteOk(world.Member, world.SpaceId, IdOf(ownPoll), OptionId(ownPoll, 0), OptionId(ownPoll, 1));
        await VoteOk(world.Other, world.SpaceId, IdOf(ownPoll), OptionId(ownPoll, 1));
        await VoteOk(world.Member, world.SpaceId, IdOf(ownerPoll), OptionId(ownerPoll, 2));
        await VoteOk(world.Admin, world.SpaceId, IdOf(ownerPoll), OptionId(ownerPoll, 2));
        await VoteOk(world.Member, world.SpaceId, IdOf(anonymousPoll), OptionId(anonymousPoll, 0));
        await VoteOk(world.Other, world.SpaceId, IdOf(anonymousPoll), OptionId(anonymousPoll, 0));

        var ownQuote = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Made by the member", name: "Dad"));
        var aboutMember = await CreateQuote(world.Owner, world.SpaceId, QuoteBody("Said by the member", userId: world.Member.Id, saidOn: DaysFromToday(-1)));
        var other = await CreateQuote(world.Owner, world.SpaceId, QuoteBody("Unrelated"));
        foreach (var quote in new[] { ownQuote, aboutMember, other })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.PutAsync(Url(world.SpaceId, $"/quotes/{IdOf(quote)}/favorite"), null)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.PutAsync(Url(world.SpaceId, $"/quotes/{IdOf(aboutMember)}/favorite"), null)).StatusCode);

        var export = (await GetOk(world.Member, "/api/accounts/me/export")).GetProperty("modules");
        var polls = export.GetProperty("Polls");
        Assert.Equal("Member poll?", polls.GetProperty("polls").EnumerateArray().Single().GetProperty("question").GetString());
        Assert.Equal(4, polls.GetProperty("votes").GetArrayLength());
        Assert.All(polls.GetProperty("votes").EnumerateArray(), vote => Assert.False(string.IsNullOrEmpty(vote.GetProperty("question").GetString())));
        var quotes = export.GetProperty("Quotes");
        Assert.Equal(2, quotes.GetProperty("quotes").GetArrayLength());
        Assert.Single(quotes.GetProperty("quotes").EnumerateArray(), item => item.GetProperty("saidAboutMe").GetBoolean());
        Assert.Single(quotes.GetProperty("quotes").EnumerateArray(), item => item.GetProperty("createdByMe").GetBoolean());
        Assert.Equal(3, quotes.GetProperty("favorites").GetArrayLength());
        var otherExport = (await GetOk(world.Other, "/api/accounts/me/export")).GetProperty("modules");
        Assert.Equal(0, otherExport.GetProperty("Polls").GetProperty("polls").GetArrayLength());
        Assert.Equal(2, otherExport.GetProperty("Polls").GetProperty("votes").GetArrayLength());
        Assert.Equal(0, otherExport.GetProperty("Quotes").GetProperty("favorites").GetArrayLength());

        await DeleteAccount(world.Member);

        var votes = await WithDb(db => db.PollVotes.AsNoTracking().ToListAsync());
        Assert.DoesNotContain(votes, vote => vote.UserId == world.Member.Id);
        Assert.Equal(3, votes.Count);
        var favorites = await WithDb(db => db.QuoteFavorites.AsNoTracking().ToListAsync());
        Assert.DoesNotContain(favorites, favorite => favorite.UserId == world.Member.Id);
        Assert.Single(favorites);

        var kept = await GetPoll(world.Owner, world.SpaceId, IdOf(ownPoll));
        Assert.Equal("Member poll?", kept.GetProperty("question").GetString());
        var creator = kept.GetProperty("createdBy");
        Assert.Equal(JsonValueKind.Null, creator.GetProperty("userId").ValueKind);
        Assert.Equal("Former member", creator.GetProperty("displayName").GetString());
        Assert.True(creator.GetProperty("isFormerMember").GetBoolean());
        Assert.False(creator.GetProperty("hasAvatar").GetBoolean());
        Assert.Equal(new[] { 0, 1, 0 }, new[] { Count(kept, 0), Count(kept, 1), Count(kept, 2) });
        Assert.Equal(1, kept.GetProperty("totalVoters").GetInt32());
        Assert.Equal(new[] { world.Other.Id }, VoterIds(kept, 1));
        Assert.DoesNotContain(memberName, kept.GetRawText());
        Assert.True(kept.GetProperty("canManage").GetBoolean());
        Assert.False((await GetPoll(world.Other, world.SpaceId, IdOf(ownPoll))).GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Vote(world.Other, world.SpaceId, IdOf(ownPoll), OptionId(ownPoll, 2))).StatusCode);

        var shared = await GetPoll(world.Owner, world.SpaceId, IdOf(ownerPoll));
        Assert.Equal(1, Count(shared, 2));
        Assert.Equal(new[] { world.Admin.Id }, VoterIds(shared, 2));
        var secret = await GetPoll(world.Owner, world.SpaceId, IdOf(anonymousPoll));
        Assert.Equal(1, Count(secret, 0));
        Assert.Equal(1, secret.GetProperty("totalVoters").GetInt32());

        var attributed = await GetOk(world.Owner, Url(world.SpaceId, $"/quotes/{IdOf(aboutMember)}"));
        Assert.Equal(memberName, attributed.GetProperty("attributedToName").GetString());
        Assert.Equal(JsonValueKind.Null, attributed.GetProperty("attributedTo").ValueKind);
        Assert.Equal("Said by the member", attributed.GetProperty("text").GetString());
        Assert.Equal(1, attributed.GetProperty("favoriteCount").GetInt32());
        Assert.Equal(["Said by the member"], (await Items(await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes?search=quincy")))).Select(item => item.GetProperty("text").GetString()!).ToList());

        var authored = await GetOk(world.Owner, Url(world.SpaceId, $"/quotes/{IdOf(ownQuote)}"));
        Assert.Equal(JsonValueKind.Null, authored.GetProperty("createdBy").GetProperty("userId").ValueKind);
        Assert.Equal("Former member", authored.GetProperty("createdBy").GetProperty("displayName").GetString());
        Assert.True(authored.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal("Dad", authored.GetProperty("attributedToName").GetString());
        Assert.Equal(0, authored.GetProperty("favoriteCount").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.DeleteAsync(Url(world.SpaceId, $"/quotes/{IdOf(ownQuote)}"))).StatusCode);

        var rows = await WithDb(db => db.Polls.AsNoTracking().Where(poll => poll.SpaceId == world.SpaceId).ToListAsync());
        Assert.Single(rows, poll => poll.CreatedById is null);
    }

    [Fact]
    public async Task Leaving_or_being_removed_keeps_votes_polls_and_quotes_and_marks_the_person_as_former()
    {
        var world = await GroupSpace();
        var poll = await CreatePoll(world.Member, world.SpaceId, PollBody("Leaver poll?"));
        var voted = await CreatePoll(world.Owner, world.SpaceId, PollBody("Owner poll?"));
        await VoteOk(world.Member, world.SpaceId, IdOf(voted), OptionId(voted, 1));
        await VoteOk(world.Other, world.SpaceId, IdOf(voted), OptionId(voted, 1));
        var quote = await CreateQuote(world.Owner, world.SpaceId, QuoteBody("Quoted leaver", userId: world.Member.Id));
        var own = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Own quote"));
        await world.Member.Client.PutAsync(Url(world.SpaceId, $"/quotes/{IdOf(quote)}/favorite"), null);

        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.PostAsync(Url(world.SpaceId, "/leave"), null)).StatusCode);

        var view = await GetPoll(world.Owner, world.SpaceId, IdOf(voted));
        Assert.Equal(2, Count(view, 1));
        Assert.Equal(2, view.GetProperty("totalVoters").GetInt32());
        Assert.Contains(world.Member.Id, VoterIds(view, 1));
        var leaver = view.GetProperty("options")[1].GetProperty("voters").EnumerateArray().Single(voter => voter.GetProperty("userId").GetGuid() == world.Member.Id);
        Assert.True(leaver.GetProperty("isFormerMember").GetBoolean());
        Assert.False(string.IsNullOrEmpty(leaver.GetProperty("displayName").GetString()));

        var created = await GetPoll(world.Owner, world.SpaceId, IdOf(poll));
        Assert.True(created.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(world.Member.Id, created.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.True(created.GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await Vote(world.Other, world.SpaceId, IdOf(poll), OptionId(poll, 0))).StatusCode);

        var attributed = await GetOk(world.Owner, Url(world.SpaceId, $"/quotes/{IdOf(quote)}"));
        Assert.True(attributed.GetProperty("attributedTo").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(1, attributed.GetProperty("favoriteCount").GetInt32());
        Assert.True((await GetOk(world.Owner, Url(world.SpaceId, $"/quotes/{IdOf(own)}"))).GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        await AssertNotFoundProblem(await world.Member.Client.GetAsync(Url(world.SpaceId, $"/polls/{IdOf(poll)}")), "former member poll");
        await AssertNotFoundProblem(await world.Member.Client.GetAsync(Url(world.SpaceId, "/quotes")), "former member quotes");

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Other);
        var afterRemoval = await GetPoll(world.Owner, world.SpaceId, IdOf(voted));
        Assert.Equal(2, Count(afterRemoval, 1));
        Assert.Equal(2, afterRemoval.GetProperty("options")[1].GetProperty("voters").GetArrayLength());
        Assert.All(afterRemoval.GetProperty("options")[1].GetProperty("voters").EnumerateArray(), voter => Assert.True(voter.GetProperty("isFormerMember").GetBoolean()));
        Assert.Equal(3, await WithDb(db => db.PollVotes.CountAsync()));
    }
}
