using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ListsLifecycleTests : ListsTestBase
{
    private Task<List<Framily.Api.Shared.Notifications.Notification>> AssignedRows(Guid userId) =>
        WithDb(db => db.Notifications.AsNoTracking().Where(row => row.UserId == userId && row.Type == "list.item_assigned").ToListAsync());

    [Fact]
    public async Task Assigning_an_item_notifies_the_assignee_once_with_the_documented_payload()
    {
        var world = await GroupSpace();
        await Rename(world.Member, "Mina Maker");
        var list = await CreateList(world.Member, world.SpaceId, title: "Move out");
        var item = await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Pack the kitchen", assigneeUserId = world.Other.Id });

        var row = (await AssignedRows(world.Other.Id)).Single();
        Assert.Equal(world.SpaceId, row.SpaceId);
        using var payload = JsonDocument.Parse(row.PayloadJson);
        Assert.Equal(world.SpaceId, payload.RootElement.GetProperty("spaceId").GetGuid());
        Assert.Equal("Game night", payload.RootElement.GetProperty("spaceName").GetString());
        Assert.Equal(IdOf(list), payload.RootElement.GetProperty("listId").GetGuid());
        Assert.Equal("Move out", payload.RootElement.GetProperty("listTitle").GetString());
        Assert.Equal("Pack the kitchen", payload.RootElement.GetProperty("itemText").GetString());
        Assert.Equal("Mina Maker", payload.RootElement.GetProperty("by").GetString());

        var url = ListUrl(world.SpaceId, IdOf(list), $"/items/{IdOf(item)}");
        await world.Member.Client.PutAsJsonAsync(url, new { text = "Pack the kitchen again", assigneeUserId = world.Other.Id });
        Assert.Single(await AssignedRows(world.Other.Id));

        await world.Member.Client.PutAsJsonAsync(url, new { text = "Pack the kitchen again", assigneeUserId = world.Admin.Id });
        Assert.Single(await AssignedRows(world.Admin.Id));
        Assert.Single(await AssignedRows(world.Other.Id));
    }

    [Fact]
    public async Task Assigning_an_item_to_yourself_or_nobody_sends_nothing()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Mine", assigneeUserId = world.Member.Id });
        await AddItem(world.Member, world.SpaceId, IdOf(list), "Nobody");
        Assert.Empty(await WithDb(db => db.Notifications.Where(row => row.Type == "list.item_assigned").ToListAsync()));
    }

    [Fact]
    public async Task Open_items_with_a_due_date_show_up_in_the_space_and_personal_calendar_as_list_items()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, title: "Trip");
        var due = DaysFromToday(3);
        var open = await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Book flights", dueDate = due });
        var done = await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Renew passport", dueDate = due });
        await AddItem(world.Member, world.SpaceId, IdOf(list), "No date");
        Assert.Equal(HttpStatusCode.OK, (await SetDone(world.Member, world.SpaceId, IdOf(list), IdOf(done), true)).StatusCode);

        var range = $"from={DaysFromToday(0)}&to={DaysFromToday(10)}";
        foreach (var url in new[] { Url(world.SpaceId, "/calendar?" + range), "/api/me/calendar?external=false&" + range })
        {
            var entries = (await GetOk(world.Other, url)).GetProperty("items").EnumerateArray().Where(entry => entry.GetProperty("type").GetString() == "list_item").ToList();
            var entry = Assert.Single(entries);
            Assert.Equal(IdOf(open), entry.GetProperty("id").GetGuid());
            Assert.Equal(world.SpaceId, entry.GetProperty("spaceId").GetGuid());
            Assert.Equal("Book flights", entry.GetProperty("title").GetString());
            Assert.Equal(due, entry.GetProperty("start").GetString());
            Assert.True(entry.GetProperty("allDay").GetBoolean());
            Assert.Equal(IdOf(list), entry.GetProperty("listId").GetGuid());
        }

        var outside = (await GetOk(world.Other, Url(world.SpaceId, $"/calendar?from={DaysFromToday(5)}&to={DaysFromToday(10)}"))).GetProperty("items").EnumerateArray();
        Assert.DoesNotContain(outside, entry => entry.GetProperty("type").GetString() == "list_item");
    }

    [Fact]
    public async Task Archived_deleted_or_disabled_lists_leave_the_calendar()
    {
        var world = await GroupSpace();
        var due = DaysFromToday(2);
        var archived = await CreateList(world.Member, world.SpaceId, title: "Archived");
        var deleted = await CreateList(world.Member, world.SpaceId, title: "Deleted");
        var kept = await CreateList(world.Member, world.SpaceId, title: "Kept");
        foreach (var list in new[] { archived, deleted, kept })
        {
            await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Due", dueDate = due });
        }

        await world.Member.Client.PostAsync(ListUrl(world.SpaceId, IdOf(archived), "/archive"), null);
        await world.Member.Client.DeleteAsync(ListUrl(world.SpaceId, IdOf(deleted)));
        var url = Url(world.SpaceId, $"/calendar?from={DaysFromToday(0)}&to={DaysFromToday(10)}");
        Assert.Equal(IdOf(kept), Assert.Single((await GetOk(world.Other, url)).GetProperty("items").EnumerateArray(), entry => entry.GetProperty("type").GetString() == "list_item").GetProperty("listId").GetGuid());

        await SetModule(world.Owner, world.SpaceId, "lists", false);
        Assert.DoesNotContain((await GetOk(world.Other, url)).GetProperty("items").EnumerateArray(), entry => entry.GetProperty("type").GetString() == "list_item");
    }

    [Fact]
    public async Task Deleting_an_account_keeps_shared_lists_anonymised_and_removes_the_wishlist_of_that_person()
    {
        var world = await GroupSpace();
        const string name = "Zed Quincy";
        await Rename(world.Member, name);
        var shared = await CreateList(world.Member, world.SpaceId, title: "Shared");
        var assigned = await AddItem(world.Other, world.SpaceId, IdOf(shared), extra: new { text = "For Zed", assigneeUserId = world.Member.Id });
        await AddItem(world.Member, world.SpaceId, IdOf(shared), "Zed's item");
        await SetDone(world.Member, world.SpaceId, IdOf(shared), IdOf(assigned), true);
        var wishlist = await CreateList(world.Member, world.SpaceId, "Wishlist", "Zed wishes");
        await AddItem(world.Other, world.SpaceId, IdOf(wishlist), "A gift");

        var export = (await GetOk(world.Member, "/api/accounts/me/export")).GetProperty("modules").GetProperty("Lists");
        Assert.Equal(2, export.GetProperty("lists").GetArrayLength());
        Assert.Equal(3, export.GetProperty("items").GetArrayLength());

        await DeleteAccount(world.Member);

        var detail = await GetList(world.Other, world.SpaceId, IdOf(shared));
        Assert.True(detail.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("createdBy").GetProperty("userId").ValueKind);
        var mine = detail.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("text").GetString() == "Zed's item");
        Assert.True(mine.GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
        var done = ItemById(detail, IdOf(assigned));
        Assert.True(done.GetProperty("done").GetBoolean());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("assignee").ValueKind);
        Assert.DoesNotContain(name, detail.GetRawText());

        await AssertProblem(await world.Other.Client.GetAsync(ListUrl(world.SpaceId, IdOf(wishlist))), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(0, await WithDb(db => db.Lists.CountAsync(row => row.Id == IdOf(wishlist))));
        Assert.Equal(0, await WithDb(db => db.ListItems.CountAsync(row => row.ListId == IdOf(wishlist))));
    }

    [Fact]
    public async Task Removing_a_member_keeps_their_lists_and_archives_their_wishlist()
    {
        var world = await GroupSpace();
        var shared = await CreateList(world.Member, world.SpaceId, title: "Shared");
        var wishlist = await CreateList(world.Member, world.SpaceId, "Wishlist");
        await AddItem(world.Other, world.SpaceId, IdOf(wishlist), "Gift");

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Member);

        var archivedLists = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists?archived=true")));
        Assert.Equal([IdOf(wishlist)], archivedLists.Select(IdOf).ToArray());
        var openLists = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists")));
        Assert.Equal([IdOf(shared)], openLists.Select(IdOf).ToArray());
        Assert.True(openLists[0].GetProperty("createdBy").GetProperty("isFormerMember").GetBoolean());
    }

    [Fact]
    public async Task Lists_of_one_space_are_invisible_in_another_space()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var otherSpace = await CreateSpace(world.Member, name: "Elsewhere");
        await AssertProblem(await world.Member.Client.GetAsync(ListUrl(otherSpace, IdOf(list))), HttpStatusCode.NotFound, "not_found");
        Assert.Empty(await Items(await world.Member.Client.GetAsync(Url(otherSpace, "/lists"))));
    }
}
