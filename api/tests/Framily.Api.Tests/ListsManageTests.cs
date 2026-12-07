using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class ListsManageTests : ListsTestBase
{
    [Fact]
    public async Task Creating_a_list_returns_the_documented_shape_and_audits_it()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId, "BucketList", "Before I am 40", description: "Big things");

        Assert.Equal("Before I am 40", list.GetProperty("title").GetString());
        Assert.Equal("Big things", list.GetProperty("description").GetString());
        Assert.Equal("BucketList", list.GetProperty("kind").GetString());
        Assert.Equal(0, list.GetProperty("itemCount").GetInt32());
        Assert.Equal(0, list.GetProperty("doneCount").GetInt32());
        Assert.False(list.GetProperty("ownerOnlyView").GetBoolean());
        Assert.Equal(world.Member.Id, list.GetProperty("createdBy").GetProperty("userId").GetGuid());
        Assert.True(list.GetProperty("canManage").GetBoolean());
        Assert.Equal(JsonValueKind.Null, list.GetProperty("archivedAt").ValueKind);
        Assert.False(list.TryGetProperty("items", out _));
        Assert.True(await AuditContains("list.created", world.SpaceId));
    }

    [Theory]
    [InlineData("Checklist")]
    [InlineData("BucketList")]
    [InlineData("Wishlist")]
    [InlineData("Shopping")]
    [InlineData("Packing")]
    [InlineData("Custom")]
    public async Task Every_kind_can_be_created(string kind)
    {
        var world = await GroupSpace();
        Assert.Equal(kind, (await CreateList(world.Member, world.SpaceId, kind)).GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Invalid_lists_are_rejected_with_field_errors()
    {
        var world = await GroupSpace();
        var url = Url(world.SpaceId, "/lists");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = "", kind = "Checklist" }), HttpStatusCode.BadRequest, "validation_failed", "title");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = new string('x', 81), kind = "Checklist" }), HttpStatusCode.BadRequest, "validation_failed", "title");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = "T", kind = "Checklist", description = new string('x', 301) }), HttpStatusCode.BadRequest, "validation_failed", "description");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = "T", kind = "Nope" }), HttpStatusCode.BadRequest, "validation_failed", "kind");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = "T", kind = "3" }), HttpStatusCode.BadRequest, "validation_failed", "kind");
        await AssertProblem(await world.Member.Client.PostAsJsonAsync(url, new { title = "T", kind = "Checklist", wishlistOwnerUserId = world.Other.Id }), HttpStatusCode.BadRequest, "validation_failed", "wishlistOwnerUserId");
    }

    [Fact]
    public async Task A_wishlist_can_only_be_created_for_someone_else_by_an_admin_or_owner_and_only_for_a_member()
    {
        var world = await GroupSpace();
        var own = await CreateList(world.Member, world.SpaceId, "Wishlist");
        Assert.True(own.GetProperty("ownerOnlyView").GetBoolean());
        Assert.Equal(world.Member.Id, own.GetProperty("wishlistOwner").GetProperty("userId").GetGuid());

        var url = Url(world.SpaceId, "/lists");
        await AssertProblem(
            await world.Member.Client.PostAsJsonAsync(url, new { title = "For other", kind = "Wishlist", wishlistOwnerUserId = world.Other.Id }),
            HttpStatusCode.Forbidden, "forbidden");

        var byAdmin = await CreateList(world.Admin, world.SpaceId, "Wishlist", wishlistOwner: world.Other.Id);
        Assert.False(byAdmin.GetProperty("ownerOnlyView").GetBoolean());
        Assert.Equal(world.Other.Id, byAdmin.GetProperty("wishlistOwner").GetProperty("userId").GetGuid());
        Assert.True((await GetList(world.Other, world.SpaceId, IdOf(byAdmin))).GetProperty("ownerOnlyView").GetBoolean());

        var stranger = await NewUser();
        await AssertProblem(
            await world.Admin.Client.PostAsJsonAsync(url, new { title = "For stranger", kind = "Wishlist", wishlistOwnerUserId = stranger.Id }),
            HttpStatusCode.BadRequest, "validation_failed", "wishlistOwnerUserId");
    }

    [Fact]
    public async Task Lists_are_paged_newest_first_filtered_by_kind_and_archived_state()
    {
        var world = await GroupSpace();
        var first = await CreateList(world.Member, world.SpaceId, "Checklist", "One");
        var second = await CreateList(world.Member, world.SpaceId, "Shopping", "Two");
        var third = await CreateList(world.Member, world.SpaceId, "Shopping", "Three");
        Assert.Equal(HttpStatusCode.OK, (await world.Member.Client.PostAsync(ListUrl(world.SpaceId, IdOf(first), "/archive"), null)).StatusCode);

        var open = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists")));
        Assert.Equal([IdOf(third), IdOf(second)], open.Select(IdOf).ToArray());

        var archived = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists?archived=true")));
        Assert.Equal([IdOf(first)], archived.Select(IdOf).ToArray());

        var shopping = await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists?kind=shopping")));
        Assert.Equal(2, shopping.Count);
        Assert.Empty(await Items(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists?kind=Packing"))));
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists?kind=Nope")), HttpStatusCode.BadRequest, "validation_failed", "kind");

        var page = await GetOk(world.Other, Url(world.SpaceId, "/lists?limit=1"));
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());
        var cursor = page.GetProperty("nextCursor").GetString();
        var next = await GetOk(world.Other, Url(world.SpaceId, $"/lists?limit=1&cursor={Uri.EscapeDataString(cursor!)}"));
        Assert.Equal(IdOf(second), IdOf(next.GetProperty("items")[0]));
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        await AssertProblem(await world.Other.Client.GetAsync(Url(world.SpaceId, "/lists?cursor=garbage")), HttpStatusCode.BadRequest, "validation_failed", "cursor");
    }

    [Fact]
    public async Task The_detail_returns_all_items_in_position_order_and_the_overview_counts_progress()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var a = await AddItem(world.Member, world.SpaceId, IdOf(list), "A");
        var b = await AddItem(world.Other, world.SpaceId, IdOf(list), "B");
        await AddItem(world.Member, world.SpaceId, IdOf(list), "C");
        Assert.Equal(HttpStatusCode.OK, (await SetDone(world.Admin, world.SpaceId, IdOf(list), IdOf(b), true)).StatusCode);

        var detail = await GetList(world.Owner, world.SpaceId, IdOf(list));
        Assert.Equal(new List<string?> { "A", "B", "C" }, detail.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("text").GetString()).ToList());
        Assert.Equal(new List<int> { 0, 1, 2 }, detail.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("position").GetInt32()).ToList());
        Assert.Equal(3, detail.GetProperty("itemCount").GetInt32());
        Assert.Equal(1, detail.GetProperty("doneCount").GetInt32());
        var overview = (await Items(await world.Owner.Client.GetAsync(Url(world.SpaceId, "/lists")))).Single();
        Assert.Equal(3, overview.GetProperty("itemCount").GetInt32());
        Assert.Equal(1, overview.GetProperty("doneCount").GetInt32());
        Assert.False(overview.TryGetProperty("items", out _));
        Assert.Equal(IdOf(a), IdOf(detail.GetProperty("items")[0]));
    }

    [Fact]
    public async Task Only_the_creator_the_wishlist_owner_and_admins_can_change_archive_and_delete_a_list()
    {
        var world = await GroupSpace();
        var list = await CreateList(world.Member, world.SpaceId);
        var id = IdOf(list);
        var body = new { title = "Renamed", description = "Now with text" };

        await AssertProblem(await world.Other.Client.PutAsJsonAsync(ListUrl(world.SpaceId, id), body), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.PostAsync(ListUrl(world.SpaceId, id, "/archive"), null), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblem(await world.Other.Client.DeleteAsync(ListUrl(world.SpaceId, id)), HttpStatusCode.Forbidden, "forbidden");
        Assert.False((await GetList(world.Other, world.SpaceId, id)).GetProperty("canManage").GetBoolean());

        var renamed = await Body(await world.Member.Client.PutAsJsonAsync(ListUrl(world.SpaceId, id), body));
        Assert.Equal("Renamed", renamed.GetProperty("title").GetString());
        Assert.Equal("Now with text", renamed.GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.OK, (await world.Admin.Client.PutAsJsonAsync(ListUrl(world.SpaceId, id), new { title = "Admin edit" })).StatusCode);
        await AssertProblem(await world.Member.Client.PutAsJsonAsync(ListUrl(world.SpaceId, id), new { title = "" }), HttpStatusCode.BadRequest, "validation_failed", "title");

        var archived = await Body(await world.Member.Client.PostAsync(ListUrl(world.SpaceId, id, "/archive"), null));
        Assert.NotEqual(JsonValueKind.Null, archived.GetProperty("archivedAt").ValueKind);
        Assert.True(await AuditContains("list.archived", world.SpaceId));
        var restored = await Body(await world.Admin.Client.PostAsync(ListUrl(world.SpaceId, id, "/unarchive"), null));
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("archivedAt").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.Client.DeleteAsync(ListUrl(world.SpaceId, id))).StatusCode);
        Assert.True(await AuditContains("list.deleted", world.SpaceId));
        await AssertProblem(await world.Member.Client.GetAsync(ListUrl(world.SpaceId, id)), HttpStatusCode.NotFound, "not_found");
        Assert.Empty(await Items(await world.Member.Client.GetAsync(Url(world.SpaceId, "/lists"))));
        Assert.Equal(1, await WithDb(db => db.Lists.CountAsync(row => row.Id == id && row.DeletedAt != null)));
    }

    [Fact]
    public async Task A_space_can_hold_at_most_100_lists()
    {
        var world = await GroupSpace();
        await WithDb(async db =>
        {
            for (var index = 0; index < 100; index++)
            {
                db.Lists.Add(new Framily.Api.Modules.Lists.SharedList
                {
                    Id = Guid.NewGuid(),
                    SpaceId = world.SpaceId,
                    CreatedById = world.Owner.Id,
                    Title = $"List {index}",
                    Kind = Framily.Api.Modules.Lists.ListKind.Custom,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        await AssertProblem(
            await world.Member.Client.PostAsJsonAsync(Url(world.SpaceId, "/lists"), new { title = "One too many", kind = "Custom" }),
            HttpStatusCode.Conflict, "limit_reached");
    }

    [Fact]
    public async Task The_lists_module_can_be_switched_off_per_space()
    {
        var world = await GroupSpace();
        await SetModule(world.Owner, world.SpaceId, "lists", false);
        await AssertProblem(await world.Member.Client.GetAsync(Url(world.SpaceId, "/lists")), HttpStatusCode.NotFound, "module_disabled");
        var outsider = await NewUser();
        await AssertProblem(await outsider.Client.GetAsync(Url(world.SpaceId, "/lists")), HttpStatusCode.NotFound, "not_found");
    }
}
