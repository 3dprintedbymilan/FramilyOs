using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public abstract class ListsTestBase : PollsTestBase
{
    protected static string ListUrl(Guid spaceId, Guid listId, string suffix = "") => Url(spaceId, $"/lists/{listId}{suffix}");

    protected static Task<JsonElement> CreateList(
        TestUser user, Guid spaceId, string kind = "Checklist", string title = "Groceries", Guid? wishlistOwner = null, string? description = null)
    {
        var body = new Dictionary<string, object?> { ["title"] = title, ["kind"] = kind };
        if (wishlistOwner is not null) { body["wishlistOwnerUserId"] = wishlistOwner; }
        if (description is not null) { body["description"] = description; }
        return CreatedBody(user, Url(spaceId, "/lists"), body);
    }

    protected static Task<JsonElement> AddItem(TestUser user, Guid spaceId, Guid listId, string text = "Milk", object? extra = null) =>
        CreatedBody(user, ListUrl(spaceId, listId, "/items"), extra ?? new { text });

    protected static Task<JsonElement> GetList(TestUser user, Guid spaceId, Guid listId) => GetOk(user, ListUrl(spaceId, listId));

    protected static Task<HttpResponseMessage> Reserve(TestUser user, Guid spaceId, Guid listId, Guid itemId) =>
        user.Client.PutAsync(ListUrl(spaceId, listId, $"/items/{itemId}/reserve"), null);

    protected static Task<HttpResponseMessage> Unreserve(TestUser user, Guid spaceId, Guid listId, Guid itemId) =>
        user.Client.DeleteAsync(ListUrl(spaceId, listId, $"/items/{itemId}/reserve"));

    protected static Task<HttpResponseMessage> SetDone(TestUser user, Guid spaceId, Guid listId, Guid itemId, bool done) =>
        user.Client.PutAsJsonAsync(ListUrl(spaceId, listId, $"/items/{itemId}/done"), new { done });

    protected static JsonElement ItemById(JsonElement list, Guid itemId) =>
        list.GetProperty("items").EnumerateArray().Single(item => IdOf(item) == itemId);

    protected static List<Guid> ItemOrder(JsonElement list) => list.GetProperty("items").EnumerateArray().Select(IdOf).ToList();

    protected static async Task<string> RawGet(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} answered {(int)response.StatusCode}: {text}");
        return text;
    }

    protected Task<int> AuditCount() => WithDb(db => db.AuditEntries.CountAsync());

    protected Task<int> NotificationCount() => WithDb(db => db.Notifications.CountAsync());
}
