using System.Net;
using System.Text;
using MimeKit;

namespace Framily.Api.Shared.Email;

public sealed record EmailContent(
    string Locale,
    string Heading,
    IReadOnlyList<string> Paragraphs,
    string? ButtonLabel = null,
    string? ButtonUrl = null,
    string? Note = null,
    string? FooterText = null,
    string? FooterLinkLabel = null,
    string? FooterLinkUrl = null,
    string? LogoUrl = null);

public static class EmailLayout
{
    private const string Brand = "#6d3fd6";

    public static string Render(EmailContent content)
    {
        Func<string, string> encode = WebUtility.HtmlEncode;
        var html = new StringBuilder();
        var fallbackLabel = content.Locale == "nl"
            ? "Werkt de knop niet? Kopieer deze link in je browser:"
            : "If the button does not work, copy this link into your browser:";

        html.Append("<!doctype html><html lang=\"").Append(encode(content.Locale)).Append("\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<meta name=\"color-scheme\" content=\"light\"><title>").Append(encode(content.Heading)).Append("</title></head>")
            .Append("<body style=\"margin:0;padding:0;background:#f4f0fb;\">");

        html.Append("<div style=\"display:none;max-height:0;overflow:hidden;opacity:0;color:transparent;\">")
            .Append(encode(content.Paragraphs.FirstOrDefault() ?? content.Heading)).Append("</div>");

        html.Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"background:#f4f0fb;padding:24px 12px;\"><tr><td align=\"center\">")
            .Append("<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" style=\"max-width:560px;\">");

        html.Append("<tr><td style=\"padding:0 8px 16px;font-family:Segoe UI,Roboto,Helvetica,Arial,sans-serif;\">")
            .Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\"><tr>")
            .Append("<td width=\"36\" height=\"36\" align=\"center\" valign=\"middle\" bgcolor=\"").Append(Brand).Append("\" style=\"background:").Append(Brand)
            .Append(";border-radius:10px;color:#ffffff;font-size:20px;line-height:36px;\">")
            .Append(LogoMark(content, encode)).Append("</td>")
            .Append("<td style=\"padding-left:10px;font-size:22px;font-weight:800;color:#1d1630;\">Framily</td></tr></table></td></tr>");

        html.Append("<tr><td style=\"background:#ffffff;border-radius:18px;padding:32px 28px;border:1px solid #e3d9f3;font-family:Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#1d1630;\">")
            .Append("<h1 style=\"margin:0 0 16px;font-size:22px;line-height:1.3;color:#1d1630;\">").Append(encode(content.Heading)).Append("</h1>");

        foreach (var paragraph in content.Paragraphs)
        {
            html.Append("<p style=\"margin:0 0 14px;font-size:16px;line-height:1.55;color:#3a3150;\">")
                .Append(encode(paragraph).Replace("\n", "<br>")).Append("</p>");
        }

        if (content.ButtonLabel is not null && content.ButtonUrl is not null)
        {
            var url = encode(content.ButtonUrl);
            html.Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" style=\"margin:22px 0;\"><tr>")
                .Append("<td bgcolor=\"").Append(Brand).Append("\" style=\"border-radius:12px;\">")
                .Append("<a href=\"").Append(url).Append("\" style=\"display:inline-block;padding:14px 26px;font-size:16px;font-weight:700;color:#ffffff;text-decoration:none;border-radius:12px;background:")
                .Append(Brand).Append(";\">").Append(encode(content.ButtonLabel)).Append("</a></td></tr></table>")
                .Append("<p style=\"margin:0 0 6px;font-size:13px;line-height:1.5;color:#6b6280;\">").Append(fallbackLabel).Append("</p>")
                .Append("<p style=\"margin:0 0 14px;font-size:12px;line-height:1.5;word-break:break-all;color:#6b6280;\"><a href=\"").Append(url)
                .Append("\" style=\"color:").Append(Brand).Append(";\">").Append(url).Append("</a></p>");
        }

        if (!string.IsNullOrWhiteSpace(content.Note))
        {
            html.Append("<p style=\"margin:18px 0 0;font-size:14px;line-height:1.5;color:#6b6280;\">").Append(encode(content.Note)).Append("</p>");
        }

        html.Append("</td></tr>");

        html.Append("<tr><td style=\"padding:18px 8px 0;font-family:Segoe UI,Roboto,Helvetica,Arial,sans-serif;font-size:12px;line-height:1.6;color:#7d7494;text-align:center;\">");
        if (!string.IsNullOrWhiteSpace(content.FooterText))
        {
            html.Append(encode(content.FooterText));
            if (content.FooterLinkUrl is not null && content.FooterLinkLabel is not null)
            {
                html.Append(" <a href=\"").Append(encode(content.FooterLinkUrl)).Append("\" style=\"color:").Append(Brand).Append(";\">")
                    .Append(encode(content.FooterLinkLabel)).Append("</a>");
            }

            html.Append("<br>");
        }

        html.Append("Framily &middot; ").Append(content.Locale == "nl" ? "Jouw privéplek voor vrienden en familie" : "Your private space for friends and family")
            .Append("</td></tr></table></td></tr></table></body></html>");
        return html.ToString();
    }

    private static string LogoMark(EmailContent content, Func<string, string> encode)
    {
        var origin = OriginOf(content.ButtonUrl ?? content.FooterLinkUrl);
        var logo = content.LogoUrl ?? (origin is null ? null : origin + "/icon-192.png");
        return logo is null
            ? "&#9829;"
            : "<img src=\"" + encode(logo) + "\" width=\"36\" height=\"36\" alt=\"&#9829;\" style=\"display:block;border:0;border-radius:10px;width:36px;height:36px;color:#ffffff;font-size:20px;\">";
    }

    private static string? OriginOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;

    public static MimeMessage CreateMessage(string fromAddress, string to, string subject, string plainText, string html, string? unsubscribeUrl = null)
    {
        var from = MailboxAddress.Parse(fromAddress);
        var sender = string.IsNullOrWhiteSpace(from.Name) ? new MailboxAddress("Framily", from.Address) : from;

        var message = new MimeMessage();
        message.From.Add(sender);
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Headers.Add("Auto-Submitted", "auto-generated");
        if (unsubscribeUrl is not null)
        {
            message.Headers.Add("List-Unsubscribe", $"<{unsubscribeUrl}>");
        }

        message.Body = new BodyBuilder { TextBody = plainText, HtmlBody = html }.ToMessageBody();
        return message;
    }
}
