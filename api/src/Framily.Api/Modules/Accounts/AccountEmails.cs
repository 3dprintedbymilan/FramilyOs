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

public sealed class SmtpAccountEmailSender(IOptions<SmtpOptions> options, ILogger<SmtpAccountEmailSender> logger) : IAccountEmailSender
{
    private readonly SmtpOptions settings = options.Value;

    public Task SendConfirmationAsync(string to, string locale, string link, CancellationToken cancellationToken) =>
        SendAsync(to, AccountEmailTemplates.Confirmation(locale, link), cancellationToken);

    public Task SendPasswordResetAsync(string to, string locale, string link, CancellationToken cancellationToken) =>
        SendAsync(to, AccountEmailTemplates.PasswordReset(locale, link), cancellationToken);

    private async Task SendAsync(string to, (string Subject, string Body) content, CancellationToken cancellationToken)
    {
        try
        {
            var message = new MimeMessage();
            message.From.Add(MailboxAddress.Parse(settings.From));
            message.To.Add(MailboxAddress.Parse(to));
            message.Subject = content.Subject;
            message.Body = new TextPart("plain") { Text = content.Body };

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
