using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Framily.Api.Tests;

public sealed class CalendarRemindersTests : CalendarTestBase
{
    private static string Birthday(DateOnly day) => $"2000-{day:MM-dd}";

    [Fact]
    public async Task Birthdays_notify_every_other_member_one_day_before_and_on_the_day_but_never_the_birthday_person()
    {
        var (owner, admin, member, other, _) = await CalendarSpace();
        await SetProfile(member, Birthday(Today.AddDays(1)));

        Assert.Equal(3, await RunReminders(Today));

        var rows = await Reminders("birthday.upcoming");
        Assert.Equal(new[] { owner.Id, admin.Id, other.Id }.Order(), rows.Select(row => row.UserId).Order());
        Assert.DoesNotContain(rows, row => row.UserId == member.Id);
        var payload = Payload(rows[0]);
        Assert.Equal(1, payload.GetProperty("daysBefore").GetInt32());
        Assert.Equal(Day(Today.AddDays(1)), payload.GetProperty("date").GetString());
        Assert.Equal(Today.AddDays(1).Year - 2000, payload.GetProperty("turning").GetInt32());
        Assert.Equal("Calendar space", payload.GetProperty("spaceName").GetString());
        Assert.StartsWith("Test User", payload.GetProperty("name").GetString());
        Assert.False(payload.TryGetProperty("title", out _));
        Assert.All(rows, row => Assert.NotNull(row.SpaceId));

        Assert.Equal(3, await RunReminders(Today.AddDays(1)));
        var onTheDay = (await Reminders("birthday.upcoming")).Where(row => Payload(row).GetProperty("daysBefore").GetInt32() == 0).ToList();
        Assert.Equal(3, onTheDay.Count);
        Assert.DoesNotContain(onTheDay, row => row.UserId == member.Id);
    }

    [Fact]
    public async Task Running_the_job_again_never_notifies_twice()
    {
        var (_, _, member, _, _) = await CalendarSpace();
        await SetProfile(member, Birthday(Today.AddDays(1)));

        Assert.Equal(3, await RunReminders(Today));
        Assert.Equal(0, await RunReminders(Today));
        Assert.Equal(0, await RunReminders(Today));

        Assert.Equal(3, (await Reminders("birthday.upcoming")).Count);
    }

    [Fact]
    public async Task A_member_who_joins_after_the_first_run_is_reminded_by_the_next_run_only_once()
    {
        var (owner, _, member, _, spaceId) = await CalendarSpace();
        await SetProfile(member, Birthday(Today.AddDays(1)));
        await RunReminders(Today);
        var late = await NewUser();
        await JoinSpace(owner, spaceId, late);

        Assert.Equal(1, await RunReminders(Today));
        Assert.Equal(0, await RunReminders(Today));

        Assert.Single(await Reminders("birthday.upcoming", late.Id));
    }

    [Fact]
    public async Task Birthdays_that_are_not_shared_or_not_due_send_nothing()
    {
        var (_, _, member, other, _) = await CalendarSpace();
        await SetProfile(member, Birthday(Today.AddDays(1)), false);
        await SetProfile(other, Birthday(Today.AddDays(2)));

        Assert.Equal(0, await RunReminders(Today));

        Assert.Empty(await Reminders("birthday.upcoming"));
    }

    [Fact]
    public async Task A_leap_day_birthday_is_reminded_for_28_February_in_a_non_leap_year()
    {
        var (_, _, member, _, _) = await CalendarSpace();
        await SetProfile(member, "2000-02-29");

        Assert.Equal(3, await RunReminders(new DateOnly(2027, 2, 27)));
        Assert.Equal(3, await RunReminders(new DateOnly(2027, 2, 28)));

        var rows = await Reminders("birthday.upcoming");
        Assert.Equal(6, rows.Count);
        Assert.All(rows, row => Assert.Equal("2027-02-28", Payload(row).GetProperty("date").GetString()));
        Assert.Equal(3, await RunReminders(new DateOnly(2028, 2, 28)));
        Assert.Contains(await Reminders("birthday.upcoming"), row => Payload(row).GetProperty("date").GetString() == "2028-02-29");
    }

    [Theory]
    [InlineData(7)]
    [InlineData(1)]
    [InlineData(0)]
    public async Task An_important_date_notifies_every_member_exactly_remindDaysBefore_days_ahead(int days)
    {
        var (owner, admin, member, other, spaceId) = await CalendarSpace();
        await CreateDate(member, spaceId, DateBody("Anniversary dinner", Birthday(Today.AddDays(days)), remindDaysBefore: days));

        foreach (var offset in new[] { 7, 1, 0 }.Where(offset => offset != days))
        {
            Assert.Equal(0, await RunReminders(Today.AddDays(days - offset)));
        }

        Assert.Equal(4, await RunReminders(Today));
        Assert.Equal(0, await RunReminders(Today));

        var rows = await Reminders("date.upcoming");
        Assert.Equal(new[] { owner.Id, admin.Id, member.Id, other.Id }.Order(), rows.Select(row => row.UserId).Order());
        var payload = Payload(rows[0]);
        Assert.Equal("Anniversary dinner", payload.GetProperty("title").GetString());
        Assert.Equal(days, payload.GetProperty("daysBefore").GetInt32());
        Assert.Equal(Day(Today.AddDays(days)), payload.GetProperty("date").GetString());
        Assert.False(payload.TryGetProperty("name", out _));
        Assert.False(payload.TryGetProperty("turning", out _));
    }

    [Fact]
    public async Task One_off_deleted_and_module_disabled_dates_send_nothing()
    {
        var (owner, _, _, _, spaceId) = await CalendarSpace();
        await CreateDate(owner, spaceId, DateBody("Wrong year one-off", Day(Today.AddYears(-1).AddDays(1)), "Custom", repeatsYearly: false));
        var removed = (await CreateDate(owner, spaceId, DateBody("Removed", Day(Today.AddDays(1)), "Custom", repeatsYearly: false))).GetProperty("id").GetGuid();
        await owner.Client.DeleteAsync(DatesUrl(spaceId, $"/{removed}"));
        Assert.Equal(0, await RunReminders(Today));

        await CreateDate(owner, spaceId, DateBody("Tomorrow once", Day(Today.AddDays(1)), "Custom", repeatsYearly: false));
        await SetModule(owner, spaceId, "calendar", false);
        Assert.Equal(0, await RunReminders(Today));

        await SetModule(owner, spaceId, "calendar", true);
        Assert.Equal(4, await RunReminders(Today));
        Assert.Equal("Tomorrow once", Payload((await Reminders("date.upcoming"))[0]).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Reminders_are_emailed_only_to_members_who_keep_email_notifications_on()
    {
        var (owner, admin, member, other, _) = await CalendarSpace();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await other.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = false })).StatusCode);
        await SetProfile(member, Birthday(Today.AddDays(1)));
        await RunReminders(Today);
        await WithDb(db => db.Notifications.Where(row => row.Type != "birthday.upcoming").ExecuteDeleteAsync());
        var sender = new FakeNotificationEmailSender();

        var handled = await WithDb(db => new NotificationEmailService(
            db, sender, Options.Create(new AccountsOptions { WebBaseUrl = "https://app.example" }),
            new FixedTimeProvider(DateTimeOffset.UtcNow.AddMinutes(1)), NullLogger<NotificationEmailService>.Instance).SendPendingAsync(CancellationToken.None));

        Assert.Equal(2, handled);
        Assert.Equal(new[] { owner.Email, admin.Email }.Order(), sender.Sent.Select(email => email.To).Order());
        Assert.All(sender.Sent, email =>
        {
            Assert.Contains("birthday", email.Subject, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("https://app.example/calendar", email.Body);
        });
    }

}
