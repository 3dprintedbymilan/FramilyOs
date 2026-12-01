using Framily.Api.Shared.Email;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Framily.Api.Modules.Accounts;

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "no-reply@framily.app";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);
}

public interface IAccountEmailSender
{
    Task SendConfirmationAsync(string to, string locale, string link, CancellationToken cancellationToken);

    Task SendPasswordResetAsync(string to, string locale, string link, CancellationToken cancellationToken);
}

public static class AccountEmailTemplates
{
    public static (string Subject, string Body) Confirmation(string locale, string link) => locale == "nl"
        ? ("Bevestig je e-mailadres voor Framily", $"Welkom bij Framily! Bevestig je e-mailadres via deze link:\n\n{link}\n\nHeb je dit niet aangevraagd? Dan kun je deze e-mail negeren.")
        : ("Confirm your email for Framily", $"Welcome to Framily! Confirm your email address with this link:\n\n{link}\n\nIf you did not request this you can ignore this email.");

    public static (string Subject, string Body) PasswordReset(string locale, string link) => locale == "nl"
        ? ("Wachtwoord opnieuw instellen", $"Stel je Framily-wachtwoord opnieuw in via deze link:\n\n{link}\n\nHeb je dit niet aangevraagd? Dan kun je deze e-mail negeren.")
        : ("Reset your password", $"Reset your Framily password with this link:\n\n{link}\n\nIf you did not request this you can ignore this email.");
}

public static class AccountEmailHtml
{
    public static string Confirmation(string locale, string link) => EmailLayout.Render(locale == "nl"
        ? new EmailContent("nl", "Bevestig je e-mailadres", ["Welkom bij Framily! Bevestig je e-mailadres om je account te activeren."],
            "E-mailadres bevestigen", link, "Heb je dit niet aangevraagd? Dan kun je deze e-mail negeren.")
        : new EmailContent("en", "Confirm your email address", ["Welcome to Framily! Confirm your email address to activate your account."],
            "Confirm email address", link, "If you did not request this you can ignore this email."));

    public static string PasswordReset(string locale, string link) => EmailLayout.Render(locale == "nl"
        ? new EmailContent("nl", "Wachtwoord opnieuw instellen", ["We kregen een verzoek om het wachtwoord van je Framily-account opnieuw in te stellen. De link is een beperkte tijd geldig."],
            "Nieuw wachtwoord kiezen", link, "Heb je dit niet aangevraagd? Dan kun je deze e-mail negeren, je wachtwoord blijft ongewijzigd.")
        : new EmailContent("en", "Reset your password", ["We received a request to reset the password of your Framily account. The link is valid for a limited time."],
            "Choose a new password", link, "If you did not request this you can ignore this email, your password stays unchanged."));
}

public sealed class SmtpAccountEmailSender(IOptions<SmtpOptions> options, ILogger<SmtpAccountEmailSender> logger) : IAccountEmailSender
{
    private readonly SmtpOptions settings = options.Value;

    public Task SendConfirmationAsync(string to, string locale, string link, CancellationToken cancellationToken) =>
        SendAsync(to, AccountEmailTemplates.Confirmation(locale, link), AccountEmailHtml.Confirmation(locale, link), cancellationToken);

    public Task SendPasswordResetAsync(string to, string locale, string link, CancellationToken cancellationToken) =>
        SendAsync(to, AccountEmailTemplates.PasswordReset(locale, link), AccountEmailHtml.PasswordReset(locale, link), cancellationToken);

    private async Task SendAsync(string to, (string Subject, string Body) content, string html, CancellationToken cancellationToken)
    {
        try
        {
            var message = EmailLayout.CreateMessage(settings.From, to, content.Subject, content.Body, html);

            using var client = new SmtpClient();
            await client.ConnectAsync(settings.Host!, settings.Port, SecureSocketOptions.StartTlsWhenAvailable, cancellationToken);
            if (!string.IsNullOrWhiteSpace(settings.Username))
            {
                await client.AuthenticateAsync(settings.Username, settings.Password ?? "", cancellationToken);
            }

            await client.SendAsync(FormatOptions.Default, new MailKit.SendRequest(message), cancellationToken);
            await client.DisconnectAsync(true, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Sending account email failed");
        }
    }
}

public sealed class LoggingAccountEmailSender(ILogger<LoggingAccountEmailSender> logger) : IAccountEmailSender
{
    public Task SendConfirmationAsync(string to, string locale, string link, CancellationToken cancellationToken)
    {
        logger.LogWarning("SMTP is not configured. Confirmation link for {Recipient}: {Link}", to, link);
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string to, string locale, string link, CancellationToken cancellationToken)
    {
        logger.LogWarning("SMTP is not configured. Password reset link for {Recipient}: {Link}", to, link);
        return Task.CompletedTask;
    }
}
