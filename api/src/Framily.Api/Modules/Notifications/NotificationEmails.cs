using System.Text.Json;
using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using Framily.Api.Shared.Email;
using Quartz;

namespace Framily.Api.Modules.Notifications;

public sealed record NotificationEmail(string To, string Subject, string Body, string? Html = null, string? UnsubscribeUrl = null);

public interface INotificationEmailSender
{
    Task SendAsync(NotificationEmail email, CancellationToken cancellationToken);
}

public sealed class SmtpNotificationEmailSender(IOptions<SmtpOptions> options) : INotificationEmailSender
{
    private readonly SmtpOptions settings = options.Value;

    public async Task SendAsync(NotificationEmail email, CancellationToken cancellationToken)
    {
        var message = EmailLayout.CreateMessage(settings.From, email.To, email.Subject, email.Body, email.Html ?? EmailLayout.Render(new EmailContent("en", email.Subject, [email.Body])), email.UnsubscribeUrl);

        using var client = new SmtpClient();
        await client.ConnectAsync(settings.Host!, settings.Port, SecureSocketOptions.StartTlsWhenAvailable, cancellationToken);
        if (!string.IsNullOrWhiteSpace(settings.Username))
        {
            await client.AuthenticateAsync(settings.Username, settings.Password ?? "", cancellationToken);
        }

        await client.SendAsync(FormatOptions.Default, new MailKit.SendRequest(message), cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}

public sealed class LoggingNotificationEmailSender(ILogger<LoggingNotificationEmailSender> logger) : INotificationEmailSender
{
    public Task SendAsync(NotificationEmail email, CancellationToken cancellationToken)
    {
        logger.LogWarning("SMTP is not configured. Notification email for {Recipient}: {Subject}", email.To, email.Subject);
        return Task.CompletedTask;
    }
}

public static class NotificationEmailTemplates
{
    private static readonly string[] MonthsEn =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private static readonly string[] MonthsNl =
        ["januari", "februari", "maart", "april", "mei", "juni", "juli", "augustus", "september", "oktober", "november", "december"];

    public static NotificationEmail Build(string to, string locale, string type, Guid? spaceId, string payloadJson, string webBaseUrl)
    {
        var nl = locale == "nl";
        var baseUrl = webBaseUrl.TrimEnd('/');
        var (subject, line, link) = BuildText(locale, type, spaceId, payloadJson, webBaseUrl);
        var footer = nl
            ? $"Je kunt deze e-mails uitzetten in je profiel: {baseUrl}/profile"
            : $"You can turn these emails off in your profile: {baseUrl}/profile";
        var open = nl ? "Bekijk het in Framily" : "Open it in Framily";
        var footerLabel = nl ? "Instellingen" : "Settings";
        var footerText = nl ? "Je ontvangt deze e-mail omdat je lid bent van een Framily-ruimte. Je kunt deze e-mails uitzetten in je profiel:" : "You receive this email because you are a member of a Framily space. You can turn these emails off in your profile:";
        var html = EmailLayout.Render(new EmailContent(nl ? "nl" : "en", subject, line.Split('\n', StringSplitOptions.RemoveEmptyEntries), open, link, null, footerText, footerLabel, $"{baseUrl}/profile"));
        return new NotificationEmail(to, subject, $"{line}\n\n{open}: {link}\n\n--\n{footer}\n", html, $"{baseUrl}/profile");
    }

    public static (string Subject, string Line, string Link) BuildText(string locale, string type, Guid? spaceId, string payloadJson, string webBaseUrl)
    {
        var nl = locale == "nl";
        var baseUrl = webBaseUrl.TrimEnd('/');
        using var document = JsonDocument.Parse(payloadJson);
        var payload = document.RootElement;
        string Text(string name) => payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        var space = Text("spaceName");
        var title = Text("title");
        var when = FormatStart(payload, nl);
        var spaceLink = spaceId is { } id ? $"{baseUrl}/spaces/{id}" : $"{baseUrl}/notifications";
        var eventLink = payload.TryGetProperty("eventId", out var eventId) && eventId.ValueKind == JsonValueKind.String && spaceId is not null
            ? $"{spaceLink}/events/{eventId.GetString()}"
            : $"{baseUrl}/notifications";

        var (subject, line, link) = type switch
        {
            "event.invited" => nl
                ? ($"Nieuw evenement: {title}", $"Er is een nieuw evenement in {space}: {title}.\nWanneer: {when}", eventLink)
                : ($"New event: {title}", $"A new event was added in {space}: {title}.\nWhen: {when}", eventLink),
            "event.updated" => nl
                ? ($"Evenement gewijzigd: {title}", $"Het evenement {title} in {space} is gewijzigd.\nWanneer: {when}", eventLink)
                : ($"Event updated: {title}", $"The event {title} in {space} was changed.\nWhen: {when}", eventLink),
            "event.cancelled" => nl
                ? ($"Evenement geannuleerd: {title}", $"Het evenement {title} in {space} is geannuleerd.\nHet stond gepland op: {when}", $"{spaceLink}/events")
                : ($"Event cancelled: {title}", $"The event {title} in {space} was cancelled.\nIt was planned for: {when}", $"{spaceLink}/events"),
            "event.reminder" => Reminder(nl, title, space, when, payload, eventLink),
            "memory.removal_requested" => nl
                ? ($"Verzoek om te verwijderen in {space}", $"{Text("requestedBy")} vraagt om een foto of video in {space} te verwijderen.", $"{spaceLink}/memories")
                : ($"Removal request in {space}", $"{Text("requestedBy")} asked to remove a photo or video in {space}.", $"{spaceLink}/memories"),
            "space.member_joined" => nl
                ? ($"{Text("memberName")} is lid geworden van {space}", $"{Text("memberName")} heeft zich aangesloten bij {space}.", $"{spaceLink}/members")
                : ($"{Text("memberName")} joined {space}", $"{Text("memberName")} joined {space}.", $"{spaceLink}/members"),
            "birthday.upcoming" => Upcoming(nl, true, Text("name"), space, payload, $"{baseUrl}/calendar"),
            "date.upcoming" => Upcoming(nl, false, title, space, payload, $"{spaceLink}/dates"),
            "expense.added" => nl
                ? ($"Nieuwe uitgave in {space}", $"{Text("addedBy")} voegde {Text("description")} toe in {space}.", $"{spaceLink}/expenses")
                : ($"New expense in {space}", $"{Text("addedBy")} added {Text("description")} in {space}.", $"{spaceLink}/expenses"),
            "settlement.recorded" => nl
                ? ($"Betaling geregistreerd in {space}", $"{Text("fromName")} betaalde {Text("toName")} in {space}.", $"{spaceLink}/expenses")
                : ($"Payment recorded in {space}", $"{Text("fromName")} paid {Text("toName")} in {space}.", $"{spaceLink}/expenses"),
            "poll.created" => nl
                ? ($"Nieuwe poll in {space}", $"{Text("createdBy")} stelde een vraag in {space}: {Text("question")}", $"{spaceLink}/polls")
                : ($"New poll in {space}", $"{Text("createdBy")} asked a question in {space}: {Text("question")}", $"{spaceLink}/polls"),
            "feed.comment" => nl
                ? ($"{Text("commenterName")} reageerde op je bericht", $"{Text("commenterName")} reageerde in {space}: {Text("excerpt")}", $"{spaceLink}/feed")
                : ($"{Text("commenterName")} commented on your post", $"{Text("commenterName")} commented in {space}: {Text("excerpt")}", $"{spaceLink}/feed"),
            "couple.info_updated" => nl
                ? ($"Jullie gegevens zijn bijgewerkt in {space}", $"De gegevens van jullie relatie in {space} zijn bijgewerkt.", $"{spaceLink}/couple")
                : ($"Your details were updated in {space}", $"The details of your relationship in {space} were updated.", $"{spaceLink}/couple"),
            "couple.milestone_upcoming" => CoupleMilestone(nl, Text("label"), space, payload, $"{spaceLink}/couple"),
            "couple.ended" => nl
                ? ($"{space} is gearchiveerd", $"De ruimte {space} is gearchiveerd en kan alleen nog gelezen worden.", $"{spaceLink}/couple")
                : ($"{space} was archived", $"The space {space} was archived and is now read-only.", $"{spaceLink}/couple"),
            "couple.timeline_added" => nl
                ? ($"Nieuw moment in {space}", title.Length > 0 ? $"Er is een nieuw moment toegevoegd in {space}: {title}" : $"Er is een nieuw moment toegevoegd in {space}.", $"{spaceLink}/couple/timeline")
                : ($"New moment in {space}", title.Length > 0 ? $"A new moment was added in {space}: {title}" : $"A new moment was added in {space}.", $"{spaceLink}/couple/timeline"),
            "calendar.reauth_needed" => nl
                ? ("Je agenda moet opnieuw gekoppeld worden", "De koppeling met je agenda werkt niet meer. Koppel hem opnieuw in je profiel.", $"{baseUrl}/profile")
                : ("Your calendar needs to be reconnected", "The link with your calendar stopped working. Reconnect it in your profile.", $"{baseUrl}/profile"),
            _ => nl
                ? ("Nieuwe melding op Framily", "Je hebt een nieuwe melding op Framily.", $"{baseUrl}/notifications")
                : ("New notification on Framily", "You have a new notification on Framily.", $"{baseUrl}/notifications"),
        };

        return (subject, line, link);
    }

    private static (string Subject, string Line, string Link) Upcoming(bool nl, bool birthday, string name, string space, JsonElement payload, string link)
    {
        var daysBefore = payload.TryGetProperty("daysBefore", out var value) && value.TryGetInt32(out var parsed) ? parsed : 1;
        var when = nl
            ? daysBefore switch { 0 => "vandaag", 1 => "morgen", _ => $"over {daysBefore} dagen" }
            : daysBefore switch { 0 => "today", 1 => "tomorrow", _ => $"in {daysBefore} days" };
        var turning = payload.TryGetProperty("turning", out var age) && age.TryGetInt32(out var years) ? years : (int?)null;
        if (birthday)
        {
            var extra = turning is { } n ? (nl ? $"\n{name} wordt {n}." : $"\n{name} turns {n}.") : "";
            return nl
                ? ($"Verjaardag van {name} {when}", $"{name} is {when} jarig in {space}.{extra}", link)
                : ($"{name}'s birthday is {when}", $"{name}'s birthday is {when} in {space}.{extra}", link);
        }

        return nl
            ? ($"Herinnering: {name} {when}", $"{name} is {when} in {space}.", link)
            : ($"Reminder: {name} {when}", $"{name} is {when} in {space}.", link);
    }

    private static (string Subject, string Line, string Link) CoupleMilestone(bool nl, string label, string space, JsonElement payload, string link)
    {
        var daysBefore = payload.TryGetProperty("daysBefore", out var value) && value.TryGetInt32(out var parsed) ? parsed : 1;
        var when = nl
            ? daysBefore switch { 0 => "vandaag", 1 => "morgen", _ => $"over {daysBefore} dagen" }
            : daysBefore switch { 0 => "today", 1 => "tomorrow", _ => $"in {daysBefore} days" };
        return nl
            ? ($"Jullie mijlpaal {label} is {when}", $"Jullie mijlpaal {label} in {space} is {when}.", link)
            : ($"Your milestone {label} is {when}", $"Your milestone {label} in {space} is {when}.", link);
    }

    private static (string Subject, string Line, string Link) Reminder(bool nl, string title, string space, string when, JsonElement payload, string link)
    {
        var hours = payload.TryGetProperty("hoursBefore", out var value) && value.TryGetInt32(out var parsed) ? parsed : 24;
        return nl
            ? ($"Herinnering: {title} begint over {hours} uur", $"{title} in {space} begint over {hours} uur.\nWanneer: {when}", link)
            : ($"Reminder: {title} starts in {hours} {(hours == 1 ? "hour" : "hours")}", $"{title} in {space} starts in {hours} {(hours == 1 ? "hour" : "hours")}.\nWhen: {when}", link);
    }

    private static string FormatStart(JsonElement payload, bool nl)
    {
        if (!payload.TryGetProperty("startsAt", out var startsAt) || !startsAt.TryGetDateTimeOffset(out var instant))
        {
            return "";
        }

        var zoneId = payload.TryGetProperty("timeZone", out var zone) && zone.ValueKind == JsonValueKind.String ? zone.GetString() : null;
        TimeZoneInfo timeZone;
        try
        {
            timeZone = zoneId is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            timeZone = TimeZoneInfo.Utc;
            zoneId = "UTC";
        }

        var local = TimeZoneInfo.ConvertTime(instant, timeZone);
        var month = (nl ? MonthsNl : MonthsEn)[local.Month - 1];
        return $"{local.Day} {month} {local.Year}, {local:HH:mm} ({zoneId ?? "UTC"})";
    }
}

public sealed class NotificationEmailService(
    FramilyDbContext db,
    INotificationEmailSender sender,
    IOptions<AccountsOptions> accounts,
    TimeProvider clock,
    ILogger<NotificationEmailService> logger)
{
    public const int MaxAttempts = 3;
    public const int BackoffMinutesPerAttempt = 5;
    public const int MaxBatch = 200;
    public const int MaxErrorLength = 500;
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    public async Task<int> SendPendingAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var since = now - MaxAge;
        var eligible = NotificationTypes.EmailEligible.ToArray();

        List<Candidate> candidates;
        try
        {
            candidates = await (
                from notification in db.Notifications.AsNoTracking()
                join user in db.Users.AsNoTracking() on notification.UserId equals user.Id
                where notification.EmailSentAt == null
                    && notification.EmailAttempts < MaxAttempts
                    && !notification.EmailSuppressed
                    && (notification.EmailNotBefore == null || notification.EmailNotBefore <= now)
                    && (notification.EmailNotBefore ?? notification.CreatedAt) >= since
                    && eligible.Contains(notification.Type)
                    && user.EmailNotifications
                    && user.Email != null
                    && (notification.SpaceId == null
                        || db.SpaceMembers.Any(member => member.SpaceId == notification.SpaceId && member.UserId == notification.UserId))
                orderby notification.CreatedAt
                select new Candidate(
                    notification.Id, notification.Type, notification.SpaceId, notification.PayloadJson, notification.EmailAttempts,
                    notification.EmailLastAttemptAt, user.Email!, user.Locale))
                .Take(MaxBatch)
                .ToListAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Could not load the pending notification emails");
            return 0;
        }

        var handled = 0;
        foreach (var candidate in candidates)
        {
            if (candidate.LastAttemptAt is { } last && last + TimeSpan.FromMinutes(candidate.Attempts * BackoffMinutesPerAttempt) > now)
            {
                continue;
            }

            try
            {
                if (await DeliverAsync(candidate, now, cancellationToken))
                {
                    handled++;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Could not deliver the email of notification {NotificationId}", candidate.Id);
            }
        }

        return handled;
    }

    private async Task<bool> DeliverAsync(Candidate candidate, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var claimed = await db.Notifications
            .Where(notification => notification.Id == candidate.Id && notification.EmailSentAt == null && notification.EmailAttempts == candidate.Attempts)
            .ExecuteUpdateAsync(set => set
                .SetProperty(notification => notification.EmailAttempts, candidate.Attempts + 1)
                .SetProperty(notification => notification.EmailLastAttemptAt, now), cancellationToken);
        if (claimed == 0)
        {
            return false;
        }

        try
        {
            var email = NotificationEmailTemplates.Build(
                candidate.Email, candidate.Locale, candidate.Type, candidate.SpaceId, candidate.PayloadJson, accounts.Value.WebBaseUrl);
            await sender.SendAsync(email, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Sending the email of notification {NotificationId} failed (attempt {Attempt})", candidate.Id, candidate.Attempts + 1);
            var error = $"{exception.GetType().Name}: {exception.Message}";
            error = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];
            await db.Notifications
                .Where(notification => notification.Id == candidate.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(notification => notification.EmailLastError, error), cancellationToken);
            return false;
        }

        await db.Notifications
            .Where(notification => notification.Id == candidate.Id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(notification => notification.EmailSentAt, now)
                .SetProperty(notification => notification.EmailLastError, (string?)null), cancellationToken);
        return true;
    }

    private sealed record Candidate(
        Guid Id, string Type, Guid? SpaceId, string PayloadJson, int Attempts, DateTimeOffset? LastAttemptAt, string Email, string Locale);
}

[DisallowConcurrentExecution]
public sealed class NotificationEmailJob(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<NotificationEmailJob> logger) : IJob
{
    public static readonly JobKey Key = new("notification-emails");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Notifications:EmailEnabled", true))
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<NotificationEmailService>().SendPendingAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The notification email job failed");
        }
    }
}

public sealed class NotificationRetentionService(FramilyDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan ReadRetention = TimeSpan.FromDays(90);
    public static readonly TimeSpan MaxRetention = TimeSpan.FromDays(180);
    public static readonly TimeSpan HiddenRetention = TimeSpan.FromDays(2);

    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var readCutoff = now - ReadRetention;
        var maxCutoff = now - MaxRetention;
        var hiddenCutoff = now - HiddenRetention;
        return await db.Notifications
            .Where(notification => notification.CreatedAt < maxCutoff
                || (notification.ReadAt != null && notification.CreatedAt < readCutoff)
                || (notification.InAppHidden && notification.CreatedAt < hiddenCutoff))
            .ExecuteDeleteAsync(cancellationToken);
    }
}

[DisallowConcurrentExecution]
public sealed class NotificationRetentionJob(IServiceScopeFactory scopes, ILogger<NotificationRetentionJob> logger) : IJob
{
    public static readonly JobKey Key = new("notification-retention");

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var purged = await scope.ServiceProvider.GetRequiredService<NotificationRetentionService>().PurgeAsync(cancellationToken);
            logger.LogInformation("Notification retention removed {Count} notifications", purged);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "The notification retention job failed");
        }
    }
}
