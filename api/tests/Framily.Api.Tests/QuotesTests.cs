using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class QuotesTests : PollsTestBase
{
    private static string QuoteUrl(Guid spaceId, Guid quoteId, string path = "") => Url(spaceId, $"/quotes/{quoteId}{path}");

    private static async Task<List<string>> Texts(TestUser user, Guid spaceId, string query)
    {
        var response = await user.Client.GetAsync(Url(spaceId, "/quotes" + query));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET quotes{query} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await Body(response)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()!).ToList();
    }

    [Fact]
    public async Task A_member_creates_a_quote_with_free_text_attribution_and_the_documented_shape()
    {
        var world = await GroupSpace();
        var quote = await CreateQuote(world.Member, world.SpaceId, QuoteBody("  Mind the gap  ", name: "  Grandpa  ", saidOn: DaysFromToday(-30), context: "  At the station  "));

        Assert.Equal("Mind the gap", quote.GetProperty("text").GetString());
        Assert.Equal("Grandpa", quote.GetProperty("attributedToName").GetString());
        Assert.Equal(JsonValueKind.Null, quote.GetProperty("attributedTo").ValueKind);
        Assert.Equal(DaysFromToday(-30), quote.GetProperty("saidOn").GetString());
        Assert.Equal("At the station", quote.GetProperty("context").GetString());
        Assert.Equal(0, quote.GetProperty("favoriteCount").GetInt32());
        Assert.False(quote.GetProperty("favoritedByMe").GetBoolean());
        Assert.Equal(world.Member.Id, quote.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(JsonValueKind.Null, quote.GetProperty("updatedAt").ValueKind);
        Assert.True(quote.GetProperty("canManage").GetBoolean());
        Assert.True(await AuditContains("quote.created", world.SpaceId));

        var bare = await CreateQuote(world.Other, world.SpaceId, QuoteBody("Just words"));
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("attributedToName").ValueKind);
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("attributedTo").ValueKind);
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("saidOn").ValueKind);
        Assert.Equal(JsonValueKind.Null, bare.GetProperty("context").ValueKind);

        var seenByOther = await GetOk(world.Other, QuoteUrl(world.SpaceId, IdOf(quote)));
        Assert.False(seenByOther.GetProperty("canManage").GetBoolean());
        Assert.DoesNotContain(await NotificationRows(world.Owner.Id, world.SpaceId), row => row.Type.StartsWith("quote", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Attributing_to_a_member_wins_over_free_text_and_requires_a_current_member()
    {
        var world = await GroupSpace();
        var outsider = await NewUser();
        var quote = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Said by a member", name: "Ignored", userId: world.Other.Id));
        Assert.Equal(JsonValueKind.Null, quote.GetProperty("attributedToName").ValueKind);
        var author = quote.GetProperty("attributedTo");
        Assert.Equal(world.Other.Id, author.GetProperty("userId").GetGuid());
        Assert.False(author.GetProperty("isFormerMember").GetBoolean());
        Assert.False(string.IsNullOrEmpty(author.GetProperty("displayName").GetString()));
        Assert.Null(await WithDb(db => db.Quotes.AsNoTracking().Where(row => row.Id == IdOf(quote)).Select(row => row.AttributedToName).SingleAsync()));

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), QuoteBody("x", userId: outsider.Id)), HttpStatusCode.BadRequest, "validation_failed", "attributedToUserId");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), QuoteBody("x", userId: Guid.NewGuid())), HttpStatusCode.BadRequest, "validation_failed", "attributedToUserId");

        var swapped = await Body(await Send(world.Member.Client, HttpMethod.Put, QuoteUrl(world.SpaceId, IdOf(quote)), QuoteBody("Said by a member", name: "Grandma")));
        Assert.Equal("Grandma", swapped.GetProperty("attributedToName").GetString());
        Assert.Equal(JsonValueKind.Null, swapped.GetProperty("attributedTo").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.Client.DeleteAsync(Url(world.SpaceId, $"/members/{world.Other.Id}"))).StatusCode);
        var memberQuote = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Before removal", userId: world.Admin.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.Client.DeleteAsync(Url(world.SpaceId, $"/members/{world.Admin.Id}"))).StatusCode);
        var kept = await GetOk(world.Owner, QuoteUrl(world.SpaceId, IdOf(memberQuote)));
        Assert.True(kept.GetProperty("attributedTo").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(world.Admin.Id, kept.GetProperty("attributedTo").GetProperty("userId").GetGuid());
        var editedByCreator = await Send(world.Member.Client, HttpMethod.Put, QuoteUrl(world.SpaceId, IdOf(memberQuote)), QuoteBody("After removal", userId: world.Admin.Id));
        Assert.Equal(HttpStatusCode.OK, editedByCreator.StatusCode);
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), QuoteBody("new", userId: world.Admin.Id)), HttpStatusCode.BadRequest, "validation_failed", "attributedToUserId");
    }

    [Fact]
    public async Task Invalid_quotes_are_rejected_with_400_and_name_the_field()
    {
        var world = await GroupSpace();
        var cases = new List<(string Label, Dictionary<string, object?> Body, string Field)>
        {
            ("no text", QuoteBody("  "), "text"),
            ("text too long", QuoteBody(new string('t', 501)), "text"),
            ("name too long", QuoteBody(name: new string('n', 61)), "attributedToName"),
            ("context too long", QuoteBody(context: new string('c', 301)), "context"),
            ("bad date format", QuoteBody(saidOn: "31/12/2020"), "saidOn"),
            ("impossible date", QuoteBody(saidOn: "2026-02-30"), "saidOn"),
            ("date before 1900", QuoteBody(saidOn: "1899-12-31"), "saidOn"),
            ("date in the future", QuoteBody(saidOn: DaysFromToday(5)), "saidOn"),
        };
        foreach (var (label, body, field) in cases)
        {
            var response = await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), body);
            try
            {
                await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", field);
            }
            catch (Exception exception)
            {
                throw new Xunit.Sdk.XunitException($"{label}: {exception.Message}");
            }
        }

        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), QuoteBody(new string('t', 500), name: new string('n', 60), saidOn: "1900-01-01", context: new string('c', 300)))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), QuoteBody(saidOn: DaysFromToday(1)))).StatusCode);
        Assert.Empty(await Texts(world.Member, world.SpaceId, "?search=zzzzzz"));
    }

    [Fact]
    public async Task Edit_and_delete_belong_to_the_creator_and_to_admins_and_owners()
    {
        var world = await GroupSpace();
        var quote = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Original", name: "Dad", saidOn: DaysFromToday(-3), context: "Dinner"));
        var url = QuoteUrl(world.SpaceId, IdOf(quote));

        await AssertProblem(await Send(world.Other.Client, HttpMethod.Put, url, QuoteBody("Hacked")), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");

        var edited = await Send(world.Member.Client, HttpMethod.Put, url, QuoteBody("Edited"));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var view = await Body(edited);
        Assert.Equal("Edited", view.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("attributedToName").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("saidOn").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("context").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, view.GetProperty("updatedAt").ValueKind);
        Assert.Equal(world.Member.Id, view.GetProperty("createdBy").GetProperty("userId").GetGuid());

        Assert.Equal(HttpStatusCode.OK, (await Send(world.Admin.Client, HttpMethod.Put, url, QuoteBody("Admin edit"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(world.Owner.Client, HttpMethod.Put, url, QuoteBody("Owner edit"))).StatusCode);
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, url, QuoteBody("")), HttpStatusCode.BadRequest, "validation_failed", "text");
        await AssertProblem(await Send(world.Member.Client, HttpMethod.Put, QuoteUrl(world.SpaceId, Guid.NewGuid()), QuoteBody("x")), HttpStatusCode.NotFound, "not_found");
        Assert.True(await AuditContains("quote.updated", world.SpaceId));

        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.DeleteAsync(url)).StatusCode);
        await AssertNotFoundProblem(await world.Member.Client.GetAsync(url), "deleted quote");
        await AssertNotFoundProblem(await world.Member.Client.DeleteAsync(url), "deleted twice");
        await AssertNotFoundProblem(await world.Member.Client.PutAsync(url + "/favorite", null), "favorite deleted");
        Assert.Empty(await Texts(world.Member, world.SpaceId, ""));
        Assert.True(await AuditContains("quote.deleted", world.SpaceId));
        Assert.NotNull(await WithDb(db => db.Quotes.AsNoTracking().Where(row => row.Id == IdOf(quote)).Select(row => row.DeletedAt).SingleAsync()));

        var own = await CreateQuote(world.Other, world.SpaceId);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync(QuoteUrl(world.SpaceId, IdOf(own)))).StatusCode);
    }

    [Fact]
    public async Task Quotes_are_hidden_from_outsiders_and_from_other_spaces_and_when_the_module_is_off()
    {
        var world = await GroupSpace();
        var outsider = await NewUser();
        var quote = await CreateQuote(world.Member, world.SpaceId);
        await AssertNotFoundProblem(await outsider.Client.GetAsync(Url(world.SpaceId, "/quotes")), "outsider list");
        await AssertNotFoundProblem(await outsider.Client.GetAsync(QuoteUrl(world.SpaceId, IdOf(quote))), "outsider get");
        await AssertNotFoundProblem(await outsider.Client.GetAsync(Url(world.SpaceId, "/quotes/random")), "outsider random");
        await AssertNotFoundProblem(await outsider.Client.PutAsync(QuoteUrl(world.SpaceId, IdOf(quote), "/favorite"), null), "outsider favorite");

        var elsewhere = await CreateSpace(world.Owner, name: "Elsewhere");
        await AssertNotFoundProblem(await world.Owner.Client.GetAsync(QuoteUrl(elsewhere, IdOf(quote))), "other space");

        await SetModule(world.Owner, world.SpaceId, "quotes", false);
        await AssertNotFoundProblem(await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes")), "disabled", "module_disabled");
        await AssertNotFoundProblem(await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/quotes"), QuoteBody()), "disabled create", "module_disabled");
        await SetModule(world.Owner, world.SpaceId, "quotes", true);
        Assert.Single(await Texts(world.Owner, world.SpaceId, ""));
    }

    [Fact]
    public async Task Search_is_case_insensitive_and_matches_text_context_and_names()
    {
        var world = await GroupSpace();
        await Rename(world.Other, "Zebulon Pike");
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("The Quick Brown Fox", name: "Grandpa Joe"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("Nothing special", context: "Said during the LASAGNA incident"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("Plain words", name: "Aunt Marie"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("Member quote", userId: world.Other.Id));

        Assert.Equal(["The Quick Brown Fox"], await Texts(world.Other, world.SpaceId, "?search=quick%20BROWN"));
        Assert.Equal(["Nothing special"], await Texts(world.Other, world.SpaceId, "?search=lasagna"));
        Assert.Equal(["The Quick Brown Fox"], await Texts(world.Other, world.SpaceId, "?search=GRANDPA"));
        Assert.Equal(["Plain words"], await Texts(world.Other, world.SpaceId, "?search=aunt%20marie"));
        Assert.Equal(["Member quote"], await Texts(world.Other, world.SpaceId, "?search=zebulon"));
        Assert.Equal(["Plain words"], await Texts(world.Other, world.SpaceId, "?search=%20%20plain%20%20"));
        Assert.Equal(["Plain words"], await Texts(world.Other, world.SpaceId, "?search=ar"));
        Assert.Empty(await Texts(world.Other, world.SpaceId, "?search=nonexistent"));

        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes?search=a")), HttpStatusCode.BadRequest, "validation_failed", "search");
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes?search=%20a%20")), HttpStatusCode.BadRequest, "validation_failed", "search");
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes?search=")), HttpStatusCode.BadRequest, "validation_failed", "search");
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes?search=" + new string('a', 101))), HttpStatusCode.BadRequest, "validation_failed", "search");
        Assert.Equal(4, (await Texts(world.Other, world.SpaceId, "")).Count);
    }

    [Fact]
    public async Task Search_treats_wildcards_quotes_and_backslashes_literally_and_is_injection_safe()
    {
        var world = await GroupSpace();
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("We are 100% sure"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("under_score here"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("under score there"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("path C:\\temp\\file"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("Robert'); DROP TABLE quotes;--"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("plain sentence with nothing"));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("100 percent"));

        Assert.Equal(["We are 100% sure"], await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("100%")));
        Assert.Equal(["under_score here"], await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("r_s")));
        Assert.Equal(["path C:\\temp\\file"], await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("C:\\temp")));
        Assert.Equal(["path C:\\temp\\file"], await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("\\file")));
        Assert.Equal(["Robert'); DROP TABLE quotes;--"], await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("'); DROP")));

        foreach (var hostile in new[] { "%%", "__", "%_", "_%", "%", "\\", "\\\\", "\\%", "\\_", "%\\", "'", "''", "\" OR 1=1 --", "'; DROP TABLE quotes; --", "%' OR '1'='1", "\\' OR 1=1 --", "[a-z]", ".*", "\\u0000", "\U0001F600\U0001F600" })
        {
            var response = await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes?search=" + Uri.EscapeDataString(hostile)));
            if (hostile.Trim().Length < 2)
            {
                await AssertProblem(response, HttpStatusCode.BadRequest, "validation_failed", "search");
                continue;
            }

            var found = await Items(response);
            Assert.True(found.Count <= 1, $"search '{hostile}' matched {found.Count} quotes, a wildcard must never match everything");
        }

        Assert.Equal(7, (await Texts(world.Other, world.SpaceId, "")).Count);
        Assert.Empty(await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("%%")));
        Assert.Empty(await Texts(world.Other, world.SpaceId, "?search=" + Uri.EscapeDataString("__")));

        var nul = await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes?search=ab%00cd"));
        Assert.True((int)nul.StatusCode is >= 400 and < 500, $"a NUL character answered {(int)nul.StatusCode}");
        Assert.Equal("application/problem+json", nul.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Favorites_are_idempotent_per_user_counted_and_filterable()
    {
        var world = await GroupSpace();
        var first = await CreateQuote(world.Member, world.SpaceId, QuoteBody("First"));
        var second = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Second"));
        var third = await CreateQuote(world.Member, world.SpaceId, QuoteBody("Third"));
        var url = QuoteUrl(world.SpaceId, IdOf(first), "/favorite");

        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.PutAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.PutAsync(url, null)).StatusCode);
        var mine = await GetOk(world.Other, QuoteUrl(world.SpaceId, IdOf(first)));
        Assert.Equal(1, mine.GetProperty("favoriteCount").GetInt32());
        Assert.True(mine.GetProperty("favoritedByMe").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.PutAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Admin.Client.PutAsync(QuoteUrl(world.SpaceId, IdOf(third), "/favorite"), null)).StatusCode);
        var asOwner = await GetOk(world.Owner, QuoteUrl(world.SpaceId, IdOf(first)));
        Assert.Equal(2, asOwner.GetProperty("favoriteCount").GetInt32());
        Assert.False(asOwner.GetProperty("favoritedByMe").GetBoolean());
        Assert.Equal(2, await WithDb(db => db.QuoteFavorites.CountAsync(row => row.QuoteId == IdOf(first))));

        Assert.Equal(["Third", "First"], await Texts(world.Admin, world.SpaceId, "?favorites=true"));
        Assert.Equal(["First"], await Texts(world.Other, world.SpaceId, "?favorites=true"));
        Assert.Empty(await Texts(world.Owner, world.SpaceId, "?favorites=true"));
        Assert.Equal(3, (await Texts(world.Owner, world.SpaceId, "?favorites=false")).Count);
        Assert.Equal(["First"], await Texts(world.Admin, world.SpaceId, "?favorites=true&search=fir"));

        var listed = (await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/quotes")))).Single(item => item.GetProperty("text").GetString() == "First");
        Assert.Equal(2, listed.GetProperty("favoriteCount").GetInt32());
        Assert.True(listed.GetProperty("favoritedByMe").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync(url)).StatusCode);
        var after = await GetOk(world.Admin, QuoteUrl(world.SpaceId, IdOf(first)));
        Assert.Equal(1, after.GetProperty("favoriteCount").GetInt32());
        Assert.True(after.GetProperty("favoritedByMe").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await world.Other.Client.PutAsync(QuoteUrl(world.SpaceId, Guid.NewGuid(), "/favorite"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await world.Other.Client.DeleteAsync(QuoteUrl(world.SpaceId, Guid.NewGuid(), "/favorite"))).StatusCode);
        Assert.Equal(0, (await GetOk(world.Other, QuoteUrl(world.SpaceId, IdOf(second)))).GetProperty("favoriteCount").GetInt32());
    }

    [Fact]
    public async Task Parallel_favorites_by_one_user_stay_a_single_row()
    {
        var world = await GroupSpace();
        var quote = await CreateQuote(world.Member, world.SpaceId);
        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => world.Other.Client.PutAsync(QuoteUrl(world.SpaceId, IdOf(quote), "/favorite"), null)));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NoContent, response.StatusCode));
        Assert.Equal(1, await WithDb(db => db.QuoteFavorites.CountAsync(row => row.QuoteId == IdOf(quote))));
    }

    [Fact]
    public async Task The_attributedTo_filter_selects_quotes_of_one_member()
    {
        var world = await GroupSpace();
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("By other 1", userId: world.Other.Id));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("By other 2", userId: world.Other.Id));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("By admin", userId: world.Admin.Id));
        await CreateQuote(world.Member, world.SpaceId, QuoteBody("Free text", name: "Other"));

        Assert.Equal(["By other 2", "By other 1"], await Texts(world.Owner, world.SpaceId, $"?attributedTo={world.Other.Id}"));
        Assert.Equal(["By admin"], await Texts(world.Owner, world.SpaceId, $"?attributedTo={world.Admin.Id}"));
        Assert.Empty(await Texts(world.Owner, world.SpaceId, $"?attributedTo={world.Owner.Id}"));
        Assert.Empty(await Texts(world.Owner, world.SpaceId, $"?attributedTo={Guid.NewGuid()}"));
        Assert.Equal(["By other 1"], await Texts(world.Owner, world.SpaceId, $"?attributedTo={world.Other.Id}&search=other%201"));
        using var bad = await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes?attributedTo=not-a-guid"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Random_returns_a_quote_of_this_space_or_204_when_there_are_none()
    {
        var world = await GroupSpace();
        var empty = await world.Member.Client.GetAsync(Url(world.SpaceId, "/quotes/random"));
        Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        Assert.Equal(0, empty.Content.Headers.ContentLength ?? 0);

        var elsewhere = await CreateSpace(world.Owner, name: "Elsewhere");
        await CreateQuote(world.Owner, elsewhere, QuoteBody("Not here"));
        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.GetAsync(Url(world.SpaceId, "/quotes/random"))).StatusCode);

        var only = await CreateQuote(world.Owner, world.SpaceId, QuoteBody("The only one"));
        var single = await GetOk(world.Member, Url(world.SpaceId, "/quotes/random"));
        Assert.Equal(IdOf(only), IdOf(single));
        Assert.False(single.GetProperty("canManage").GetBoolean());

        var deleted = await CreateQuote(world.Owner, world.SpaceId, QuoteBody("Deleted one"));
        await world.Owner.Client.DeleteAsync(QuoteUrl(world.SpaceId, IdOf(deleted)));
        for (var attempt = 0; attempt < 6; attempt++)
        {
            Assert.Equal(IdOf(only), IdOf(await GetOk(world.Member, Url(world.SpaceId, "/quotes/random"))));
        }

        for (var index = 0; index < 5; index++)
        {
            await CreateQuote(world.Owner, world.SpaceId, QuoteBody($"Extra {index}"));
        }

        var seen = new HashSet<Guid>();
        for (var attempt = 0; attempt < 40; attempt++)
        {
            seen.Add(IdOf(await GetOk(world.Member, Url(world.SpaceId, "/quotes/random"))));
        }

        Assert.True(seen.Count > 1, "random must not always return the same quote");
    }

    [Fact]
    public async Task Quotes_are_ordered_by_saidOn_then_creation_with_undated_quotes_last_and_page_without_gaps()
    {
        var world = await GroupSpace();
        var created = new Dictionary<string, Guid>();
        async Task Add(string text, string? saidOn)
        {
            created[text] = IdOf(await CreateQuote(world.Member, world.SpaceId, QuoteBody(text, saidOn: saidOn)));
        }

        await Add("undated-1", null);
        await Add("old", DaysFromToday(-400));
        await Add("recent-a", DaysFromToday(-2));
        await Add("undated-2", null);
        await Add("recent-b", DaysFromToday(-2));
        await Add("today", DaysFromToday(0));
        await Add("undated-3", null);
        await Add("ancient", "1950-06-01");

        var expected = new[] { "today", "recent-b", "recent-a", "old", "ancient", "undated-3", "undated-2", "undated-1" };
        Assert.Equal(expected, await Texts(world.Other, world.SpaceId, ""));

        foreach (var size in new[] { 1, 2, 3, 5 })
        {
            var collected = new List<string>();
            string? cursor = null;
            var guard = 0;
            do
            {
                var suffix = cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor);
                var page = await Body(await world.Other.Client.GetAsync(Url(world.SpaceId, $"/quotes?limit={size}" + suffix)));
                collected.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()!));
                cursor = page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null ? null : page.GetProperty("nextCursor").GetString();
                guard++;
            }
            while (cursor is not null && guard < 20);

            Assert.Equal(expected, collected);
        }

        Assert.Equal(8, (await Texts(world.Other, world.SpaceId, "?limit=500")).Count);
        Assert.Single(await Texts(world.Other, world.SpaceId, "?limit=0"));
        Assert.Equal(["recent-b", "recent-a"], await Texts(world.Other, world.SpaceId, "?search=recent"));
    }

    [Fact]
    public async Task Malformed_quote_cursors_limits_and_bodies_never_produce_a_server_error()
    {
        var world = await GroupSpace();
        var quote = await CreateQuote(world.Owner, world.SpaceId);
        string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var guid = Guid.NewGuid().ToString("N");
        foreach (var cursor in new[] { "", "!!!", "abc", Encode("garbage"), Encode($"n.{guid}"), Encode($"x.1.{guid}"), Encode($"-1.1.{guid}"), Encode($"99999999999.1.{guid}"), Encode($"1.99999999999999999999.{guid}"), Encode($"n.1.{Guid.NewGuid()}"), new string('A', 5000), "%00" })
        {
            using var response = await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes?cursor=" + Uri.EscapeDataString(cursor)));
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"cursor '{cursor}' answered {(int)response.StatusCode}");
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        foreach (var cursor in new[] { Encode($"n.0.{guid}"), Encode($"0.0.{guid}"), Encode($"{DateOnly.MaxValue.DayNumber}.{DateTime.MaxValue.Ticks}.{guid}") })
        {
            using var response = await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes?cursor=" + Uri.EscapeDataString(cursor)));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        foreach (var limit in new[] { "-1", "0", "51", "999999999999", "abc", "", "1.5" })
        {
            using var response = await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes?limit=" + Uri.EscapeDataString(limit)));
            Assert.True((int)response.StatusCode < 500, $"limit '{limit}' answered {(int)response.StatusCode}");
        }

        foreach (var flag in new[] { "maybe", "1", "", "null" })
        {
            using var response = await world.Owner.Client.GetAsync(Url(world.SpaceId, "/quotes?favorites=" + flag));
            Assert.True((int)response.StatusCode < 500, $"favorites '{flag}' answered {(int)response.StatusCode}");
        }

        foreach (var json in new[] { "", "null", "[]", "{", "\"x\"", "{\"text\":5}", "{\"text\":\"a\",\"attributedToUserId\":\"nope\"}", "{\"text\":\"a\",\"saidOn\":{}}" })
        {
            foreach (var (method, path) in new[] { (HttpMethod.Post, "/quotes"), (HttpMethod.Put, $"/quotes/{IdOf(quote)}") })
            {
                using var response = await SendRaw(world.Owner.Client, method, Url(world.SpaceId, path), json);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{method} {path} with '{json}' answered {(int)response.StatusCode}");
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            }
        }
    }
}
