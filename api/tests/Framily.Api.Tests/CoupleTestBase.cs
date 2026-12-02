using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Framily.Api.Modules.Couple;
using Framily.Api.Shared.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Framily.Api.Tests;

public sealed record CoupleWorld(TestUser First, TestUser Second, Guid SpaceId);

public abstract class CoupleTestBase : PollsTestBase
{
    protected static string CoupleUrl(Guid spaceId, string suffix = "") => Url(spaceId, "/couple" + suffix);

    protected static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    protected static string Day(DateOnly day) => day.ToString("yyyy-MM-dd");

    protected async Task<CoupleWorld> CoupleSpace(string name = "Us")
    {
        var first = await NewUser();
        var second = await NewUser();
        var spaceId = await CreateSpace(first, "Couple", name);
        await JoinSpace(first, spaceId, second);
        return new CoupleWorld(first, second, spaceId);
    }

    protected static async Task<JsonElement> SetInfo(TestUser user, Guid spaceId, string? startDate, string? nickname = null)
    {
        var response = await user.Client.PutAsJsonAsync(CoupleUrl(spaceId), new { startDate, nickname });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"PUT couple answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await Body(response);
    }

    protected static Task<JsonElement> AddEntry(TestUser user, Guid spaceId, string title = "First trip", string? date = null, string kind = "Trip", object? extra = null) =>
        CreatedBody(user, CoupleUrl(spaceId, "/timeline"), extra ?? new { title, date = date ?? Day(Today.AddDays(-30)), kind });

    protected static Task<JsonElement> AddNote(TestUser user, Guid spaceId, string body = "Remember the lake", string? title = "Lake", string visibility = "Mine") =>
        CreatedBody(user, CoupleUrl(spaceId, "/notes"), new { title, body, visibility });

    protected static Task<JsonElement> AddIdea(TestUser user, Guid spaceId, string title = "Picnic") =>
        CreatedBody(user, CoupleUrl(spaceId, "/date-nights"), new { title, notes = "Bring a blanket", location = "Park", estimatedCostCents = 2500 });

    protected Task<List<Notification>> CoupleNotifications(string type, Guid? userId = null) =>
        WithDb(db => db.Notifications.AsNoTracking().Where(row => row.Type == type && (userId == null || row.UserId == userId)).OrderBy(row => row.CreatedAt).ToListAsync());

    protected static JsonElement PayloadOf(Notification row) => JsonDocument.Parse(row.PayloadJson).RootElement;

    protected Task<int> RunMilestoneReminders(DateOnly today) =>
        WithScope(provider => provider.GetRequiredService<CoupleReminderService>().SendDueRemindersAsync(today, CancellationToken.None));

    protected async Task<T> WithScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    protected static async Task<JsonElement> JsonOf(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"answered {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }
}
