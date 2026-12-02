using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Calendar;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public abstract class CalendarTestBase : SecurityTestBase
{
    protected static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    protected static string Day(DateOnly value) => value.ToString("yyyy-MM-dd");

    protected static string DatesUrl(Guid spaceId, string path = "") => $"/api/spaces/{spaceId}/important-dates{path}";

    protected static Dictionary<string, object?> DateBody(
        string title = "Our anniversary",
        string date = "2020-05-17",
        string kind = "Anniversary",
        bool? repeatsYearly = null,
        int? remindDaysBefore = null,
        string? notes = null)
    {
        var body = new Dictionary<string, object?> { ["title"] = title, ["date"] = date, ["kind"] = kind };
        if (repeatsYearly is not null) { body["repeatsYearly"] = repeatsYearly; }
        if (remindDaysBefore is not null) { body["remindDaysBefore"] = remindDaysBefore; }
        if (notes is not null) { body["notes"] = notes; }
        return body;
    }

    protected static Task<JsonElement> CreateDate(TestUser user, Guid spaceId, Dictionary<string, object?>? body = null) =>
        CreatedBody(user, DatesUrl(spaceId), body ?? DateBody());

    protected async Task<(TestUser Owner, TestUser Admin, TestUser Member, TestUser Other, Guid SpaceId)> CalendarSpace(string type = "Friends")
    {
        var owner = await NewUser();
        var admin = await NewUser();
        var member = await NewUser();
        var other = await NewUser();
        var spaceId = await CreateSpace(owner, type, "Calendar space");
        await JoinSpace(owner, spaceId, admin, "Admin");
        await JoinSpace(owner, spaceId, member);
        await JoinSpace(owner, spaceId, other);
        return (owner, admin, member, other, spaceId);
    }

    protected static async Task<JsonElement> SetProfile(TestUser user, string? birthday, bool? shareBirthday = null, string locale = "en")
    {
        var body = new Dictionary<string, object?> { ["birthday"] = birthday, ["locale"] = locale };
        if (shareBirthday is not null) { body["shareBirthday"] = shareBirthday; }
        var response = await user.Client.PutAsJsonAsync("/api/accounts/me", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Body(response);
    }

    protected static async Task<List<JsonElement>> CalendarItems(TestUser user, string url)
    {
        var response = await user.Client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url} answered {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToList();
    }

    protected static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code, string? field = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"expected {(int)status} {code} but got {(int)response.StatusCode}: {text}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(text);
        Assert.Equal(code, document.RootElement.GetProperty("code").GetString());
        if (field is not null)
        {
            Assert.True(document.RootElement.GetProperty("errors").TryGetProperty(field, out _), $"errors does not name {field}: {text}");
        }
    }

    protected static async Task DeleteAccount(TestUser user)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) };
        Assert.Equal(HttpStatusCode.NoContent, (await user.Client.SendAsync(request)).StatusCode);
    }

    protected static string Range(DateOnly from, DateOnly to) => $"from={Day(from)}&to={Day(to)}";

    protected static List<JsonElement> OfType(IEnumerable<JsonElement> items, string type) =>
        items.Where(item => item.GetProperty("type").GetString() == type).ToList();

    protected Task<int> RunReminders(DateOnly today) =>
        WithScope(provider => provider.GetRequiredService<CalendarReminderService>().SendDueRemindersAsync(today, CancellationToken.None));

    protected async Task<T> WithScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    protected Task<List<Notification>> Reminders(string type, Guid? userId = null) =>
        WithDb(db => db.Notifications.AsNoTracking()
            .Where(row => row.Type == type && (userId == null || row.UserId == userId))
            .OrderBy(row => row.CreatedAt)
            .ToListAsync());

    protected static JsonElement Payload(Notification row) => JsonDocument.Parse(row.PayloadJson).RootElement;

    protected async Task<string> CreateFeed(TestUser user)
    {
        var response = await user.Client.PostAsync("/api/me/calendar-feed", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Body(response);
        Assert.True(body.GetProperty("enabled").GetBoolean());
        return body.GetProperty("url").GetString()!;
    }

    protected async Task<HttpResponseMessage> FetchFeed(string url, HttpClient? client = null) =>
        await (client ?? NewClient()).GetAsync(new Uri(url).AbsolutePath);

    protected async Task<string> FeedText(string url)
    {
        var response = await FetchFeed(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"feed answered {(int)response.StatusCode}: {text}");
        return text;
    }

    protected static List<string> Unfold(string ics) =>
        ics.Replace("\r\n ", "").Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();

    protected static List<List<string>> Components(string ics)
    {
        var result = new List<List<string>>();
        List<string>? current = null;
        foreach (var line in Unfold(ics))
        {
            if (line == "BEGIN:VEVENT")
            {
                current = [];
            }
            else if (line == "END:VEVENT" && current is not null)
            {
                result.Add(current);
                current = null;
            }
            else
            {
                current?.Add(line);
            }
        }

        return result;
    }

    protected static List<string> Uids(string ics) =>
        Components(ics).Select(component => component.First(line => line.StartsWith("UID:", StringComparison.Ordinal))[4..]).ToList();
}
