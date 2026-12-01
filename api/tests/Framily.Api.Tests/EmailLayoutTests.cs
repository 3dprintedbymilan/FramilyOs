using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Notifications;
using Framily.Api.Shared.Email;
using MimeKit;

namespace Framily.Api.Tests;

public sealed class EmailLayoutTests
{
    private const string Link = "https://framily.test/reset-password?email=a%40b.test&token=abc_DEF-123";

    [Fact]
    public void Html_contains_heading_button_and_a_copyable_fallback_link()
    {
        var html = AccountEmailHtml.PasswordReset("en", Link);

        Assert.Contains("Reset your password", html);
        Assert.Contains("Choose a new password", html);
        Assert.Contains("href=\"https://framily.test/reset-password?email=a%40b.test&amp;token=abc_DEF-123\"", html);
        Assert.Contains("copy this link into your browser", html);
    }

    [Fact]
    public void Header_shows_the_logo_image_from_the_web_app_with_a_text_fallback()
    {
        var html = AccountEmailHtml.Confirmation("en", Link);

        Assert.Contains("<img src=\"https://framily.test/icon-192.png\"", html);
        Assert.Contains("alt=\"&#9829;\"", html);
    }

    [Fact]
    public void Dutch_html_is_localized()
    {
        var html = AccountEmailHtml.Confirmation("nl", Link);

        Assert.Contains("lang=\"nl\"", html);
        Assert.Contains("E-mailadres bevestigen", html);
        Assert.Contains("Kopieer deze link", html);
    }

    [Fact]
    public void User_supplied_text_is_html_encoded()
    {
        var html = EmailLayout.Render(new EmailContent("en", "<b>Hi</b>", ["<script>alert(1)</script> & more"], "Go", "https://x.test/?a=1&b=\"2\""));

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.DoesNotContain("<b>Hi</b>", html);
        Assert.Contains("&amp;b=&quot;2&quot;", html);
    }

    [Fact]
    public void Message_is_multipart_alternative_with_a_display_name_and_headers()
    {
        var message = EmailLayout.CreateMessage("DoNotReply@example.test", "user@example.test", "Subject", "plain text", "<p>html</p>", "https://framily.test/profile");

        Assert.Equal("Framily", message.From.Mailboxes.Single().Name);
        Assert.Equal("auto-generated", message.Headers["Auto-Submitted"]);
        Assert.Equal("<https://framily.test/profile>", message.Headers["List-Unsubscribe"]);
        var alternative = Assert.IsType<MultipartAlternative>(message.Body);
        Assert.Equal("plain text", alternative.OfType<TextPart>().Single(part => part.IsPlain).Text);
        Assert.Equal("<p>html</p>", alternative.OfType<TextPart>().Single(part => part.IsHtml).Text);
    }

    [Fact]
    public void An_explicit_display_name_in_the_from_setting_is_kept()
    {
        var message = EmailLayout.CreateMessage("Framily Team <team@example.test>", "user@example.test", "S", "t", "<p>h</p>");

        Assert.Equal("Framily Team", message.From.Mailboxes.Single().Name);
    }

    [Fact]
    public void Notification_emails_carry_html_and_an_unsubscribe_link()
    {
        var email = NotificationEmailTemplates.Build(
            "user@example.test", "en", "space.member_joined", Guid.NewGuid(),
            "{\"spaceName\":\"Beach house\",\"memberName\":\"Alex\"}", "https://framily.test");

        Assert.NotNull(email.Html);
        Assert.Contains("Alex joined Beach house", email.Html);
        Assert.Equal("https://framily.test/profile", email.UnsubscribeUrl);
        Assert.Contains("Open it in Framily", email.Html);
    }

    [Fact]
    public void Writes_previews_when_requested()
    {
        var directory = Environment.GetEnvironmentVariable("EMAIL_PREVIEW_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "reset-en.html"), AccountEmailHtml.PasswordReset("en", Link));
        File.WriteAllText(Path.Combine(directory, "confirm-nl.html"), AccountEmailHtml.Confirmation("nl", Link));
        var notification = NotificationEmailTemplates.Build(
            "user@example.test", "en", "event.reminder", Guid.NewGuid(),
            "{\"eventId\":\"" + Guid.NewGuid() + "\",\"title\":\"Beach BBQ\",\"startsAt\":\"2026-07-18T18:00:00Z\",\"timeZone\":\"Europe/Brussels\",\"spaceName\":\"Beach house\",\"hoursBefore\":24}",
            "https://framily.test");
        File.WriteAllText(Path.Combine(directory, "reminder-en.html"), notification.Html!);
    }
}
