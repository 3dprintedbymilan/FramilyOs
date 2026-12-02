using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ListsItemsTests : ListsTestBase
{
    [Fact]
    public async Task Adding_an_item_returns_the_documented_shape()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Shopping");
        var due = DaysFromToday(5);
        var item = await AddItem(world.Other, world.SpaceId, IdOf(list), extra: new
        {
            text = "  Oat milk ", note = "The blue pack", url = "https://shop.example/milk", priceCents = 249, currency = "usd",
            assigneeUserId = world.Member.Id, dueDate = due,
        });

        Assert.Equal("Oat milk", item.GetProperty("text").GetString());
        Assert.Equal("The blue pack", item.GetProperty("note").GetString());
        Assert.Equal("https://shop.example/milk", item.GetProperty("url").GetString());
        Assert.Equal(249, item.GetProperty("priceCents").GetInt64());
        Assert.Equal("USD", item.GetProperty("currency").GetString());
        Assert.False(item.GetProperty("done").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("doneAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("doneBy").ValueKind);
        Assert.Equal(0, item.GetProperty("position").GetInt32());
        Assert.Equal(world.Member.Id, item.GetProperty("assignee").GetProperty("userId").GetGuid());
        Assert.Equal(due, item.GetProperty("dueDate").GetString());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("reservedBy").ValueKind);
        Assert.False(item.GetProperty("reservedByMe").GetBoolean());
        Assert.Equal(world.Other.Id, item.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.Equal(IdOf(list), item.GetProperty("listId").GetGuid());
        Assert.True(item.GetProperty("canManage").GetBoolean());
        Assert.True(await AuditContains("list.item.created", world.SpaceId));
    }

    [Fact]
    public async Task A_price_without_a_currency_gets_the_default_and_no_price_means_no_currency()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Wishlist");
        var priced = await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Book", priceCents = 1999 });
        Assert.Equal("EUR", priced.GetProperty("currency").GetString());
        var free = await AddItem(world.Member, world.SpaceId, IdOf(list), extra: new { text = "Card", currency = "USD" });
        Assert.Equal(JsonValueKind.Null, free.GetProperty("currency").ValueKind);
    }

    [Fact]
    public async Task Invalid_items_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var url = ListUrl(world.SpaceId, IdOf(list), "/items");
        var client = world.Member.Client;
        async Task Bad(object body, string field) =>
            await AssertProblem(await client.PostAsJsonAsync(url, body), HttpStatusCode.BadRequest, "validation_failed", field);

        await Bad(new { text = "" }, "text");
        await Bad(new { text = new string('x', 201) }, "text");
        await Bad(new { text = "ok", note = new string('x', 501) }, "note");
        await Bad(new { text = "ok", url = "http://insecure.example/a" }, "url");
        await Bad(new { text = "ok", url = "javascript:alert(1)" }, "url");
        await Bad(new { text = "ok", url = "https://user:pass@example.com/" }, "url");
        await Bad(new { text = "ok", url = "https://exa mple.com/" }, "url");
        await Bad(new { text = "ok", url = "https://example.com/" + new string('a', 500) }, "url");
        await Bad(new { text = "ok", priceCents = -1 }, "priceCents");
        await Bad(new { text = "ok", priceCents = 5, currency = "XXX" }, "currency");
        await Bad(new { text = "ok", dueDate = "2026-02-30" }, "dueDate");
        await Bad(new { text = "ok", dueDate = "1999-12-31" }, "dueDate");
        await Bad(new { text = "ok", assigneeUserId = Guid.NewGuid() }, "assigneeUserId");
        var stranger = await NewUser();
        await Bad(new { text = "ok", assigneeUserId = stranger.Id }, "assigneeUserId");
        Assert.Equal(0, (await GetList(world.Member, world.SpaceId, IdOf(list))).GetProperty("itemCount").GetInt32());
    }

    [Fact]
    public async Task Items_cannot_be_assigned_on_a_wishlist()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Wishlist");
        await AssertProblem(
            await world.Other.Client.PostAsJsonAsync(ListUrl(world.SpaceId, IdOf(list), "/items"), new { text = "Gift", assigneeUserId = world.Other.Id }),
            HttpStatusCode.BadRequest, "validation_failed", "assigneeUserId");
    }

    [Fact]
    public async Task Updating_an_item_replaces_its_fields_and_only_the_creator_list_owner_or_admins_may_change_or_delete_it()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var item = await AddItem(world.Other, world.SpaceId, IdOf(list), "Old text");
        var url = ListUrl(world.SpaceId, IdOf(list), $"/items/{IdOf(item)}");
        var third = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, third);

        await AssertProblem(await third.Client.PutAsJsonAsync(url, new { text = "Hijack" }), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await third.Client.DeleteAsync(url), HttpStatusCode.Forbidden, "forbidden");

        var updated = await Body(await world.Other.Client.PutAsJsonAsync(url, new { text = "New text", note = "n", dueDate = DaysFromToday(2) }));
        Assert.Equal("New text", updated.GetProperty("text").GetString());
        Assert.Equal("n", updated.GetProperty("note").GetString());
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PutAsJsonAsync(url, new { text = "By list creator" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Admin.Client.PutAsJsonAsync(url, new { text = "By admin" })).StatusCode);
        var cleared = await Body(await world.Other.Client.PutAsJsonAsync(url, new { text = "Cleared" }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("note").ValueKind);
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("dueDate").ValueKind);
        Assert.True(await AuditContains("list.item.updated", world.SpaceId));

        Assert.Equal(HttpStatusCode.NoContent, (await world.Other.Client.DeleteAsync(url)).StatusCode);
        Assert.True(await AuditContains("list.item.deleted", world.SpaceId));
        await AssertProblem(await world.Other.Client.DeleteAsync(url), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(0, (await GetList(world.Member, world.SpaceId, IdOf(list))).GetProperty("itemCount").GetInt32());
    }

    [Fact]
    public async Task Any_member_can_tick_an_item_and_the_who_and_when_are_recorded_and_cleared_again()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Packing");
        var item = await AddItem(world.Member, world.SpaceId, IdOf(list), "Passport");

        var done = await Body(await SetDone(world.Other, world.SpaceId, IdOf(list), IdOf(item), true));
        Assert.True(done.GetProperty("done").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, done.GetProperty("doneAt").ValueKind);
        Assert.Equal(world.Other.Id, done.GetProperty("doneBy").GetProperty("userId").GetGuid());
        Assert.True(await AuditContains("list.item.done", world.SpaceId));

        var again = await Body(await SetDone(world.Admin, world.SpaceId, IdOf(list), IdOf(item), true));
        Assert.Equal(world.Other.Id, again.GetProperty("doneBy").GetProperty("userId").GetGuid());

        var undone = await Body(await SetDone(world.Admin, world.SpaceId, IdOf(list), IdOf(item), false));
        Assert.False(undone.GetProperty("done").GetBoolean());
        Assert.Equal(JsonValueKind.Null, undone.GetProperty("doneAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, undone.GetProperty("doneBy").ValueKind);
        await AssertProblem(
            await world.Member.Client.PutAsJsonAsync(ListUrl(world.SpaceId, IdOf(list), $"/items/{IdOf(item)}/done"), new { }),
            HttpStatusCode.BadRequest, "validation_failed", "done");
    }

    [Fact]
    public async Task Reordering_needs_exactly_the_current_set_of_items_and_is_rejected_when_the_set_differs()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var id = IdOf(list);
        var a = IdOf(await AddItem(world.Member, world.SpaceId, id, "A"));
        var b = IdOf(await AddItem(world.Member, world.SpaceId, id, "B"));
        var c = IdOf(await AddItem(world.Member, world.SpaceId, id, "C"));
        var url = ListUrl(world.SpaceId, id, "/items/reorder");

        var reordered = await Body(await world.Other.Client.PostAsJsonAsync(url, new { itemIds = new[] { c, a, b } }));
        Assert.Equal([c, a, b], ItemOrder(reordered));
        Assert.Equal([c, a, b], ItemOrder(await GetList(world.Member, world.SpaceId, id)));
        var positions = (await GetList(world.Member, world.SpaceId, id)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("position").GetInt32()).ToList();
        Assert.Equal(new List<int> { 0, 1, 2 }, positions);

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { itemIds = new[] { a, b } }), HttpStatusCode.BadRequest, "invalid_order", "itemIds");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { itemIds = new[] { a, b, c, Guid.NewGuid() } }), HttpStatusCode.BadRequest, "invalid_order", "itemIds");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { itemIds = new[] { a, b, Guid.NewGuid() } }), HttpStatusCode.BadRequest, "invalid_order", "itemIds");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { itemIds = new[] { a, a, b } }), HttpStatusCode.BadRequest, "validation_failed", "itemIds");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { itemIds = new[] { "nope" } }), HttpStatusCode.BadRequest, "validation_failed", "itemIds");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { itemIds = (string[]?)null }), HttpStatusCode.BadRequest, "validation_failed", "itemIds");
        Assert.Equal([c, a, b], ItemOrder(await GetList(world.Member, world.SpaceId, id)));

        var d = IdOf(await AddItem(world.Member, world.SpaceId, id, "D"));
        Assert.Equal([c, a, b, d], ItemOrder(await GetList(world.Member, world.SpaceId, id)));
    }

    [Fact]
    public async Task A_list_holds_at_most_500_items()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var id = IdOf(list);
        await WithDb(async db =>
        {
            for (var index = 0; index < 500; index++)
            {
                db.ListItems.Add(new Framily.Api.Modules.Lists.SharedListItem
                {
                    Id = Guid.NewGuid(), ListId = id, Text = $"Item {index}", Position = index, CreatedById = world.Member.Id, CreatedAt = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        await AssertProblem(
            await world.Member.Client.PostAsJsonAsync(ListUrl(world.SpaceId, id, "/items"), new { text = "One too many" }),
            HttpStatusCode.Conflict, "limit_reached");
    }

    [Fact]
    public async Task An_archived_list_is_read_only_until_it_is_restored()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var id = IdOf(list);
        var item = await AddItem(world.Member, world.SpaceId, id, "Keep");
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PostAsync(ListUrl(world.SpaceId, id, "/archive"), null)).StatusCode);

        await AssertProblem(await world.Member.Client.PostAsJsonAsync(ListUrl(world.SpaceId, id, "/items"), new { text = "New" }), HttpStatusCode.Conflict, "list_archived");
        await AssertProblem(await world.Member.Client.PutAsJsonAsync(ListUrl(world.SpaceId, id, $"/items/{IdOf(item)}"), new { text = "Edit" }), HttpStatusCode.Conflict, "list_archived");
        await AssertProblem(await SetDone(world.Member, world.SpaceId, id, IdOf(item), true), HttpStatusCode.Conflict, "list_archived");
        await AssertProblem(await world.Member.Client.DeleteAsync(ListUrl(world.SpaceId, id, $"/items/{IdOf(item)}")), HttpStatusCode.Conflict, "list_archived");
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.GetAsync(ListUrl(world.SpaceId, id))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PostAsync(ListUrl(world.SpaceId, id, "/unarchive"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetDone(world.Member, world.SpaceId, id, IdOf(item), true)).StatusCode);
    }

    [Fact]
    public async Task Items_of_another_list_or_space_never_resolve()
    {
        var world = await GroupSpace();
        var one = await CreateList(world.Member, world.SpaceId, title: "One");
        var two = await CreateList(world.Member, world.SpaceId, title: "Two");
        var item = await AddItem(world.Member, world.SpaceId, IdOf(one), "Only in one");

        await AssertProblem(await world.Member.Client.PutAsJsonAsync(ListUrl(world.SpaceId, IdOf(two), $"/items/{IdOf(item)}"), new { text = "x" }), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await SetDone(world.Member, world.SpaceId, IdOf(two), IdOf(item), true), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await world.Member.Client.DeleteAsync(ListUrl(world.SpaceId, IdOf(two), $"/items/{IdOf(item)}")), HttpStatusCode.NotFound, "not_found");
    }
}
