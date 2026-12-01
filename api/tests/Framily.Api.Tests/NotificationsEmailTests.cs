using System.Net;
using System.Net.Http.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Notifications;
using Framily.Api.Shared.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Framily.Api.Tests;

public sealed class FakeNotificationEmailSender : INotificationEmailSender
{
    public List<NotificationEmail> Sent { get; } = [];

    public int Calls { get; private set; }

    public Func<NotificationEmail, Exception?>? Failure { get; set; }

    public Task SendAsync(NotificationEmail email, CancellationToken cancellationToken)
    {
        lock (Sent)
        {
            Calls++;
            if (Failure?.Invoke(email) is { } failure)
            {
                throw failure;
            }

            Sent.Add(email);
        }

        return Task.CompletedTask;
    }
}

public sealed class NotificationsEmailTests : NotificationsTestBase
{
    private const string WebBase = "https://app.example";

    private Task<int> Run(INotificationEmailSender sender, DateTimeOffset now) =>
        WithDb(db => new NotificationEmailService(
            db, sender, Options.Create(new AccountsOptions { WebBaseUrl = WebBase }), new FixedTimeProvider(now), NullLogger<NotificationEmailService>.Instance)
            .SendPendingAsync(CancellationToken.None));

    private static readonly DateTimeOffset Now = Noon.AddMinutes(1);

    [Fact]
    public async Task Only_eligible_types_are_emailed_and_chatty_ones_are_skipped()
    {
        var user = await NewUser();
        var eligible = new[] { "event.invited", "event.updated", "event.cancelled", "event.reminder", "memory.removal_requested", "space.member_joined" };
        var ids = new List<Guid>();
        foreach (var type in eligible)
        {
            ids.Add(await Seed(user.Id, type, createdAt: Noon));
        }

        var comment = await Seed(user.Id, "feed.comment", createdAt: Noon);
        var unknown = await Seed(user.Id, "something.new", createdAt: Noon);
        var sender = new FakeNotificationEmailSender();

        Assert.Equal(6, await Run(sender, Now));

        Assert.Equal(6, sender.Sent.Count);
        Assert.All(sender.Sent, email => Assert.Equal(user.Email, email.To));
        foreach (var id in ids)
        {
            var row = await Row(id);
            Assert.Equal(Now, row.EmailSentAt);
            Assert.Equal(1, row.EmailAttempts);
            Assert.Null(row.EmailLastError);
        }

        foreach (var id in new[] { comment, unknown })
        {
            var row = await Row(id);
            Assert.Null(row.EmailSentAt);
            Assert.Equal(0, row.EmailAttempts);
        }

        Assert.Equal(0, await Run(sender, Now.AddMinutes(1)));
        Assert.Equal(6, sender.Calls);
    }

    [Fact]
    public async Task Users_who_turned_emails_off_get_nothing()
    {
        var user = await NewUser();
        var on = await NewUser();
        Assert.Equal(HttpStatusCode.OK, (await user.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = false })).StatusCode);
        var offId = await Seed(user.Id, createdAt: Noon);
        await Seed(on.Id, createdAt: Noon);
        var sender = new FakeNotificationEmailSender();

        Assert.Equal(1, await Run(sender, Now));

        Assert.Equal(on.Email, Assert.Single(sender.Sent).To);
        Assert.Equal(0, (await Row(offId)).EmailAttempts);
    }

    [Fact]
    public async Task Old_notifications_and_users_who_left_the_space_are_not_emailed()
    {
        var owner = await NewUser();
        var member = await NewUser();
        var spaceId = await CreateSpace(owner);
        await JoinSpace(owner, spaceId, member);
        await ClearNotifications();
        await Seed(member.Id, createdAt: Noon.AddHours(-30));
        await Seed(member.Id, "event.updated", spaceId, Noon);
        await owner.Client.DeleteAsync($"/api/spaces/{spaceId}/members/{member.Id}");
        var sender = new FakeNotificationEmailSender();

        Assert.Equal(0, await Run(sender, Now));

        Assert.Equal(0, sender.Calls);
    }

    [Fact]
    public async Task Without_smtp_the_logging_sender_is_registered_and_marks_notifications_handled()
    {
        Assert.IsType<LoggingNotificationEmailSender>(Factory.Services.GetRequiredService<INotificationEmailSender>());
        var user = await NewUser();
        var id = await Seed(user.Id, createdAt: Noon);
        var sender = new LoggingNotificationEmailSender(NullLogger<LoggingNotificationEmailSender>.Instance);

        Assert.Equal(1, await Run(sender, Now));

        var row = await Row(id);
        Assert.Equal(Now, row.EmailSentAt);
        Assert.Null(row.EmailLastError);
        Assert.Equal(0, await Run(sender, Now.AddHours(1)));
    }

    [Fact]
    public async Task A_failing_sender_records_the_error_and_retries_with_backoff_up_to_three_attempts()
    {
        var user = await NewUser();
        var id = await Seed(user.Id, createdAt: Noon);
        var sender = new FakeNotificationEmailSender { Failure = _ => new InvalidOperationException(new string('x', 2000)) };

        Assert.Equal(0, await Run(sender, Noon.AddMinutes(1)));
        var first = await Row(id);
        Assert.Equal(1, first.EmailAttempts);
        Assert.Null(first.EmailSentAt);
        Assert.Contains("InvalidOperationException", first.EmailLastError);
        Assert.True(first.EmailLastError!.Length <= 500);

        Assert.Equal(0, await Run(sender, Noon.AddMinutes(4)));
        Assert.Equal(1, sender.Calls);

        await Run(sender, Noon.AddMinutes(6));
        Assert.Equal(2, (await Row(id)).EmailAttempts);

        await Run(sender, Noon.AddMinutes(15));
        Assert.Equal(2, sender.Calls);
        await Run(sender, Noon.AddMinutes(17));
        var last = await Row(id);
        Assert.Equal(3, last.EmailAttempts);
        Assert.Equal(3, sender.Calls);

        await Run(sender, Noon.AddHours(3));
        Assert.Equal(3, sender.Calls);
        Assert.Null((await Row(id)).EmailSentAt);
    }

    [Fact]
    public async Task A_retry_that_succeeds_stamps_the_send_and_clears_the_error()
    {
        var user = await NewUser();
        var id = await Seed(user.Id, createdAt: Noon);
        var sender = new FakeNotificationEmailSender { Failure = _ => new IOException("smtp down") };
        await Run(sender, Noon.AddMinutes(1));
        Assert.Contains("smtp down", (await Row(id)).EmailLastError);

        sender.Failure = null;
        Assert.Equal(1, await Run(sender, Noon.AddMinutes(7)));

        var row = await Row(id);
        Assert.Equal(Noon.AddMinutes(7), row.EmailSentAt);
        Assert.Null(row.EmailLastError);
        Assert.Equal(2, row.EmailAttempts);
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task One_failing_recipient_does_not_block_the_others()
    {
        var bad = await NewUser();
        var good = await NewUser();
        var badId = await Seed(bad.Id, createdAt: Noon);
        var goodId = await Seed(good.Id, createdAt: Noon.AddSeconds(1));
        var sender = new FakeNotificationEmailSender { Failure = email => email.To == bad.Email ? new IOException("boom") : null };

        Assert.Equal(1, await Run(sender, Now));

        Assert.Null((await Row(badId)).EmailSentAt);
        Assert.NotNull((await Row(goodId)).EmailSentAt);
        Assert.Equal(good.Email, Assert.Single(sender.Sent).To);
    }

    [Fact]
    public async Task Parallel_runs_send_every_email_exactly_once()
    {
        var user = await NewUser();
        var other = await NewUser();
        await Seed(user.Id, createdAt: Noon);
        await Seed(user.Id, "event.updated", createdAt: Noon.AddSeconds(1));
        await Seed(other.Id, createdAt: Noon.AddSeconds(2));
        var sender = new FakeNotificationEmailSender();

        var runs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Run(sender, Now)));

        Assert.Equal(3, runs.Sum());
        Assert.Equal(3, sender.Calls);
        Assert.Equal(3, sender.Sent.Count);
    }

    [Fact]
    public async Task Dutch_and_english_users_get_localized_mail_with_links_and_the_unsubscribe_hint()
    {
        var spaceOwner = await NewUser();
        var dutch = await NewUser();
        var english = await NewUser();
        var spaceId = await CreateSpace(spaceOwner, name: "Familie");
        await JoinSpace(spaceOwner, spaceId, dutch);
        await JoinSpace(spaceOwner, spaceId, english);
        Assert.Equal(HttpStatusCode.OK, (await dutch.Client.PutAsJsonAsync("/api/accounts/me", new { locale = "nl" })).StatusCode);
        await ClearNotifications();
        var eventId = Guid.NewGuid();
        var payload = $"{{\"eventId\":\"{eventId}\",\"title\":\"Barbecue\",\"startsAt\":\"2026-06-20T16:00:00+00:00\",\"timeZone\":\"Europe/Brussels\",\"spaceName\":\"Familie\"}}";
        await Seed(dutch.Id, "event.invited", spaceId, Noon, payload: payload);
        await Seed(english.Id, "event.invited", spaceId, Noon, payload: payload);
        var sender = new FakeNotificationEmailSender();

        Assert.Equal(2, await Run(sender, Now));

        var nl = sender.Sent.Single(email => email.To == dutch.Email);
        Assert.Equal("Nieuw evenement: Barbecue", nl.Subject);
        Assert.Contains("20 juni 2026, 18:00 (Europe/Brussels)", nl.Body);
        Assert.Contains($"{WebBase}/spaces/{spaceId}/events/{eventId}", nl.Body);
        Assert.Contains($"Je kunt deze e-mails uitzetten in je profiel: {WebBase}/profile", nl.Body);

        var en = sender.Sent.Single(email => email.To == english.Email);
        Assert.Equal("New event: Barbecue", en.Subject);
        Assert.Contains("20 June 2026, 18:00 (Europe/Brussels)", en.Body);
        Assert.Contains($"{WebBase}/spaces/{spaceId}/events/{eventId}", en.Body);
        Assert.Contains($"You can turn these emails off in your profile: {WebBase}/profile", en.Body);
    }

    [Theory]
    [InlineData("en", "event.updated", "Event updated: Barbecue", "/events/")]
    [InlineData("nl", "event.updated", "Evenement gewijzigd: Barbecue", "/events/")]
    [InlineData("en", "event.cancelled", "Event cancelled: Barbecue", "/events\n")]
    [InlineData("nl", "event.cancelled", "Evenement geannuleerd: Barbecue", "/events\n")]
    [InlineData("en", "event.reminder", "Reminder: Barbecue starts in 24 hours", "/events/")]
    [InlineData("nl", "event.reminder", "Herinnering: Barbecue begint over 24 uur", "/events/")]
    [InlineData("en", "memory.removal_requested", "Removal request in Familie", "/memories")]
    [InlineData("nl", "memory.removal_requested", "Verzoek om te verwijderen in Familie", "/memories")]
    [InlineData("en", "space.member_joined", "Sam joined Familie", "/members")]
    [InlineData("nl", "space.member_joined", "Sam is lid geworden van Familie", "/members")]
    public void Every_eligible_type_has_a_localized_subject_and_a_target_link(string locale, string type, string subject, string linkPart)
    {
        var spaceId = Guid.NewGuid();
        var payload = $"{{\"eventId\":\"{Guid.NewGuid()}\",\"title\":\"Barbecue\",\"startsAt\":\"2026-06-20T16:00:00+00:00\",\"timeZone\":\"Mars/Base\",\"spaceName\":\"Familie\",\"hoursBefore\":24,\"requestedBy\":\"Alex\",\"memberName\":\"Sam\"}}";

        var email = NotificationEmailTemplates.Build("a@example.test", locale, type, spaceId, payload, WebBase + "/");

        Assert.Equal(subject, email.Subject);
        Assert.Contains($"{WebBase}/spaces/{spaceId}", email.Body);
        Assert.Contains(linkPart, email.Body);
        Assert.Contains($"{WebBase}/profile", email.Body);
    }

    [Fact]
    public void Unknown_types_fall_back_to_the_notifications_page()
    {
        var email = NotificationEmailTemplates.Build("a@example.test", "en", "something.new", null, "{}", WebBase);

        Assert.Contains($"{WebBase}/notifications", email.Body);
    }

    [Fact]
    public async Task The_email_setting_defaults_to_on_updates_partially_and_is_exported()
    {
        var user = await NewUser();
        var profile = await Body(await user.Client.GetAsync("/api/accounts/me"));
        Assert.True(profile.GetProperty("emailNotifications").GetBoolean());

        var off = await user.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = false });
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False((await Body(off)).GetProperty("emailNotifications").GetBoolean());

        var theme = await Body(await user.Client.PutAsJsonAsync("/api/accounts/me", new { theme = "dark" }));
        Assert.False(theme.GetProperty("emailNotifications").GetBoolean());
        Assert.Equal("dark", theme.GetProperty("theme").GetString());

        var export = await Body(await user.Client.GetAsync("/api/accounts/me/export"));
        Assert.False(export.GetProperty("profile").GetProperty("emailNotifications").GetBoolean());

        var on = await Body(await user.Client.PutAsJsonAsync("/api/accounts/me", new { emailNotifications = true }));
        Assert.True(on.GetProperty("emailNotifications").GetBoolean());
        Assert.Equal("dark", on.GetProperty("theme").GetString());
    }

    [Fact]
    public async Task The_export_lists_notifications_and_account_deletion_removes_them()
    {
        var user = await NewUser();
        var id = await Seed(user.Id, createdAt: Noon);

        var export = await Body(await user.Client.GetAsync("/api/accounts/me/export"));
        var exported = export.GetProperty("modules").GetProperty("Notifications").EnumerateArray().Single();
        Assert.Equal(id, exported.GetProperty("id").GetGuid());

        var deleted = await user.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/accounts/me") { Content = JsonContent.Create(new { password = StrongPassword }) });
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty(await Rows("event.invited", user.Id));
    }
}
