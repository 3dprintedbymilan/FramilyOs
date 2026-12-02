using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ListsWishlistPrivacyTests : ListsTestBase
{
    private const string ReserverName = "Quirinus Zephyrine";

    private sealed record Wishlist(GroupWorld World, Guid ListId, Guid ReservedItemId, Guid FreeItemId, TestUser Reserver);

    private async Task<Wishlist> ReservedWishlist()
    {
        var world = await GroupSpace();
        await Rename(world.Other, ReserverName);
        var list = await CreateList(world.Member, world.SpaceId, "Wishlist", "Birthday");
        var reserved = await AddItem(world.Member, world.SpaceId, IdOf(list), "Headphones", new { text = "Headphones", priceCents = 9900 });
        var free = await AddItem(world.Admin, world.SpaceId, IdOf(list), "Socks");
        Assert.Equal(HttpStatusCode.OK, (await Reserve(world.Other, world.SpaceId, IdOf(list), IdOf(reserved))).StatusCode);
        return new Wishlist(world, IdOf(list), IdOf(reserved), IdOf(free), world.Other);
    }

    private static void AssertNoTrace(string text, Wishlist wishlist)
    {
        Assert.DoesNotContain(wishlist.Reserver.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ReserverName, text);
        Assert.DoesNotContain("reserv", text.Replace("reservedBy", "").Replace("reservedByMe", ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_owner_sees_reserved_items_exactly_like_free_ones()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;
        var detail = await GetList(world.Member, world.SpaceId, wishlist.ListId);

        Assert.True(detail.GetProperty("ownerOnlyView").GetBoolean());
        foreach (var item in detail.GetProperty("items").EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Null, item.GetProperty("reservedBy").ValueKind);
            Assert.False(item.GetProperty("reservedByMe").GetBoolean());
        }

        var reserved = ItemById(detail, wishlist.ReservedItemId);
        var free = ItemById(detail, wishlist.FreeItemId);
        Assert.Equal(
            reserved.EnumerateObject().Select(property => property.Name).Order().ToArray(),
            free.EnumerateObject().Select(property => property.Name).Order().ToArray());
        AssertNoTrace(await RawGet(world.Member, ListUrl(world.SpaceId, wishlist.ListId)), wishlist);
        AssertNoTrace(await RawGet(world.Member, Url(world.SpaceId, "/lists")), wishlist);
    }

    [Fact]
    public async Task The_owners_view_is_byte_for_byte_the_same_before_and_after_someone_reserves()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Wishlist");
        var id = IdOf(list);
        var item = IdOf(await AddItem(world.Admin, world.SpaceId, id, "Watch"));
        await AddItem(world.Admin, world.SpaceId, id, "Scarf");

        var detailBefore = await RawGet(world.Member, ListUrl(world.SpaceId, id));
        var overviewBefore = await RawGet(world.Member, Url(world.SpaceId, "/lists"));
        Assert.Equal(HttpStatusCode.OK, (await Reserve(world.Other, world.SpaceId, id, item)).StatusCode);
        Assert.Equal(detailBefore, await RawGet(world.Member, ListUrl(world.SpaceId, id)));
        Assert.Equal(overviewBefore, await RawGet(world.Member, Url(world.SpaceId, "/lists")));

        Assert.Equal(HttpStatusCode.OK, (await Unreserve(world.Other, world.SpaceId, id, item)).StatusCode);
        Assert.Equal(detailBefore, await RawGet(world.Member, ListUrl(world.SpaceId, id)));
    }

    [Fact]
    public async Task Reserving_changes_no_timestamp_and_creates_no_audit_row_or_notification()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Wishlist");
        var id = IdOf(list);
        var item = IdOf(await AddItem(world.Admin, world.SpaceId, id, "Watch"));
        var updatedBefore = (await GetList(world.Admin, world.SpaceId, id)).GetProperty("updatedAt").GetString();
        var audits = await AuditCount();
        var notifications = await NotificationCount();

        Assert.Equal(HttpStatusCode.OK, (await Reserve(world.Other, world.SpaceId, id, item)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Unreserve(world.Other, world.SpaceId, id, item)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Reserve(world.Other, world.SpaceId, id, item)).StatusCode);

        Assert.Equal(audits, await AuditCount());
        Assert.Equal(notifications, await NotificationCount());
        Assert.Equal(updatedBefore, (await GetList(world.Admin, world.SpaceId, id)).GetProperty("updatedAt").GetString());
        Assert.DoesNotContain(await WithDb(db => db.AuditEntries.Select(entry => entry.Action).ToListAsync()), action => action.Contains("reserv", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(await WithDb(db => db.AuditEntries.Where(entry => entry.Action.StartsWith("list.") && entry.DetailsJson != null).Select(entry => entry.DetailsJson!).ToListAsync()), details => details.Contains(world.Other.Id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task The_owner_cannot_reserve_or_unreserve_and_the_answer_is_the_same_whether_or_not_something_is_reserved()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;

        var onReserved = await Reserve(world.Member, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId);
        var onFree = await Reserve(world.Member, world.SpaceId, wishlist.ListId, wishlist.FreeItemId);
        var onUnknown = await Reserve(world.Member, world.SpaceId, wishlist.ListId, Guid.NewGuid());
        foreach (var response in new[] { onReserved, onFree, onUnknown })
        {
            await AssertProblem(response, HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(StripTrace(await onReserved.Content.ReadAsStringAsync()), StripTrace(await onFree.Content.ReadAsStringAsync()));

        foreach (var itemId in new[] { wishlist.ReservedItemId, wishlist.FreeItemId, Guid.NewGuid() })
        {
            await AssertProblem(await Unreserve(world.Member, world.SpaceId, wishlist.ListId, itemId), HttpStatusCode.Forbidden, "forbidden");
        }

        Assert.Equal(1, await WithDb(db => db.ListReservations.CountAsync()));
    }

    [Fact]
    public async Task Nothing_the_owner_does_leaks_the_reservation_in_the_responses()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;
        var listUrl = ListUrl(world.SpaceId, wishlist.ListId);

        var added = await world.Member.Client.PostAsJsonAsync(listUrl + "/items", new { text = "Own idea" });
        AssertNoTrace(await added.Content.ReadAsStringAsync(), wishlist);
        var edited = await world.Member.Client.PutAsJsonAsync($"{listUrl}/items/{wishlist.ReservedItemId}", new { text = "Headphones (blue)", priceCents = 8900 });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        AssertNoTrace(await edited.Content.ReadAsStringAsync(), wishlist);
        var received = await SetDone(world.Member, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId, true);
        Assert.Equal(HttpStatusCode.OK, received.StatusCode);
        AssertNoTrace(await received.Content.ReadAsStringAsync(), wishlist);
        var current = await GetList(world.Member, world.SpaceId, wishlist.ListId);
        var reorder = await world.Member.Client.PostAsJsonAsync(listUrl + "/items/reorder", new { itemIds = ItemOrder(current).AsEnumerable().Reverse().ToArray() });
        Assert.Equal(HttpStatusCode.OK, reorder.StatusCode);
        AssertNoTrace(await reorder.Content.ReadAsStringAsync(), wishlist);
        var archived = await world.Member.Client.PostAsync(listUrl + "/archive", null);
        AssertNoTrace(await archived.Content.ReadAsStringAsync(), wishlist);
        AssertNoTrace(await RawGet(world.Member, Url(world.SpaceId, "/lists?archived=true")), wishlist);

        var export = await RawGet(world.Member, "/api/accounts/me/export");
        Assert.DoesNotContain(wishlist.Reserver.Id.ToString(), export, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ReserverName, export);
        Assert.DoesNotContain(await NotificationRows(world.Member.Id), row => row.Type.StartsWith("list."));
        Assert.Equal(1, await WithDb(db => db.ListReservations.CountAsync()));
    }

    [Fact]
    public async Task Being_an_admin_does_not_pierce_the_surprise_when_the_wishlist_is_your_own()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Admin, world.SpaceId, "Wishlist");
        var item = IdOf(await AddItem(world.Member, world.SpaceId, IdOf(list), "Book"));
        Assert.Equal(HttpStatusCode.OK, (await Reserve(world.Member, world.SpaceId, IdOf(list), item)).StatusCode);

        var adminView = await GetList(world.Admin, world.SpaceId, IdOf(list));
        Assert.Equal(JsonValueKind.Null, ItemById(adminView, item).GetProperty("reservedBy").ValueKind);
        await AssertProblem(await Reserve(world.Admin, world.SpaceId, IdOf(list), item), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await Unreserve(world.Admin, world.SpaceId, IdOf(list), item), HttpStatusCode.Forbidden, "forbidden");

        var ownerOfSpace = await GetList(world.Owner, world.SpaceId, IdOf(list));
        Assert.Equal(world.Member.Id, ItemById(ownerOfSpace, item).GetProperty("reservedBy").GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task Other_members_see_who_reserved_what_and_the_flag_for_their_own_reservation()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;

        var asReserver = ItemById(await GetList(world.Other, world.SpaceId, wishlist.ListId), wishlist.ReservedItemId);
        Assert.True(asReserver.GetProperty("reservedByMe").GetBoolean());
        Assert.Equal(world.Other.Id, asReserver.GetProperty("reservedBy").GetProperty("userId").GetGuid());
        Assert.Equal(ReserverName, asReserver.GetProperty("reservedBy").GetProperty("displayName").GetString());

        var asAdmin = await GetList(world.Admin, world.SpaceId, wishlist.ListId);
        Assert.False(ItemById(asAdmin, wishlist.ReservedItemId).GetProperty("reservedByMe").GetBoolean());
        Assert.Equal(ReserverName, ItemById(asAdmin, wishlist.ReservedItemId).GetProperty("reservedBy").GetProperty("displayName").GetString());
        Assert.Equal(JsonValueKind.Null, ItemById(asAdmin, wishlist.FreeItemId).GetProperty("reservedBy").ValueKind);
        Assert.False(asAdmin.GetProperty("ownerOnlyView").GetBoolean());
    }

    [Fact]
    public async Task Reserving_is_first_come_idempotent_for_the_holder_and_only_the_holder_or_an_admin_can_release_it()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;
        var third = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, third);

        await AssertProblem(await Reserve(third, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId), HttpStatusCode.Conflict, "already_reserved");
        var again = await Reserve(world.Other, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True((await Body(again)).GetProperty("reservedByMe").GetBoolean());
        Assert.Equal(1, await WithDb(db => db.ListReservations.CountAsync()));

        await AssertProblem(await Unreserve(third, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal(HttpStatusCode.OK, (await Unreserve(world.Admin, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId)).StatusCode);
        Assert.Equal(0, await WithDb(db => db.ListReservations.CountAsync()));

        Assert.Equal(HttpStatusCode.OK, (await Reserve(third, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Unreserve(third, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId)).StatusCode);
        var idle = await Unreserve(third, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId);
        Assert.Equal(HttpStatusCode.OK, idle.StatusCode);
        Assert.False((await Body(idle)).GetProperty("reservedByMe").GetBoolean());
    }

    [Fact]
    public async Task Reservations_only_exist_on_wishlists_and_on_items_that_exist()
    {
        var world = await GroupSpace();
        var checklist = await CreateList(world.Member, world.SpaceId);
        var item = IdOf(await AddItem(world.Member, world.SpaceId, IdOf(checklist), "Milk"));
        await AssertProblem(await Reserve(world.Other, world.SpaceId, IdOf(checklist), item), HttpStatusCode.Conflict, "not_a_wishlist");
        await AssertProblem(await Unreserve(world.Other, world.SpaceId, IdOf(checklist), item), HttpStatusCode.Conflict, "not_a_wishlist");

        var wishlist = await CreateList(world.Member, world.SpaceId, "Wishlist");
        await AssertProblem(await Reserve(world.Other, world.SpaceId, IdOf(wishlist), Guid.NewGuid()), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(await Reserve(world.Other, world.SpaceId, IdOf(wishlist), item), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Only_the_owner_marks_a_gift_received_and_that_keeps_the_reservation_for_everyone_else()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;

        await AssertProblem(await SetDone(world.Other, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId, true), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await SetDone(world.Admin, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId, true), HttpStatusCode.Forbidden, "forbidden");

        var received = await Body(await SetDone(world.Member, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId, true));
        Assert.True(received.GetProperty("done").GetBoolean());
        var asReserver = ItemById(await GetList(world.Other, world.SpaceId, wishlist.ListId), wishlist.ReservedItemId);
        Assert.True(asReserver.GetProperty("done").GetBoolean());
        Assert.True(asReserver.GetProperty("reservedByMe").GetBoolean());
        Assert.Equal(1, await WithDb(db => db.ListReservations.CountAsync()));
    }

    [Fact]
    public async Task Anyone_can_add_gift_ideas_but_only_their_creator_the_owner_or_admins_can_edit_them()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "Wishlist");
        var idea = await AddItem(world.Other, world.SpaceId, IdOf(list), "Idea from a friend");
        var own = await AddItem(world.Member, world.SpaceId, IdOf(list), "My own wish");
        var third = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, third);

        await AssertProblem(await third.Client.PutAsJsonAsync(ListUrl(world.SpaceId, IdOf(list), $"/items/{IdOf(idea)}"), new { text = "x" }), HttpStatusCode.Forbidden, "forbidden");
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PutAsJsonAsync(ListUrl(world.SpaceId, IdOf(list), $"/items/{IdOf(own)}"), new { text = "Edited" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Member.Client.DeleteAsync(ListUrl(world.SpaceId, IdOf(list), $"/items/{IdOf(idea)}"))).StatusCode);
    }

    [Fact]
    public async Task Reservations_are_cleaned_up_when_the_reserver_deletes_their_account_or_leaves_the_space()
    {
        var wishlist = await ReservedWishlist();
        var world = wishlist.World;
        var third = await NewUser();
        await JoinSpace(world.Owner, world.SpaceId, third);

        var exported = (await GetOk(world.Other, "/api/accounts/me/export")).GetProperty("modules").GetProperty("Lists");
        Assert.Equal(wishlist.ReservedItemId, exported.GetProperty("reservations").EnumerateArray().Single().GetProperty("itemId").GetGuid());

        await RemoveFromSpace(world.Owner, world.SpaceId, world.Other);
        Assert.Equal(0, await WithDb(db => db.ListReservations.CountAsync()));
        Assert.Equal(HttpStatusCode.OK, (await Reserve(third, world.SpaceId, wishlist.ListId, wishlist.ReservedItemId)).StatusCode);

        await DeleteAccount(third);
        Assert.Equal(0, await WithDb(db => db.ListReservations.CountAsync()));
        var after = await GetList(world.Admin, world.SpaceId, wishlist.ListId);
        Assert.Equal(JsonValueKind.Null, ItemById(after, wishlist.ReservedItemId).GetProperty("reservedBy").ValueKind);
    }
}
