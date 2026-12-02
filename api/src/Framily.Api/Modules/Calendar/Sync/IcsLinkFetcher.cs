using System.Net;
using System.Text;

namespace Framily.Api.Modules.Calendar.Sync;

public sealed class IcsLinkFetcher(HttpClient http)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxRedirects = 3;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static Uri? Normalize(string? input)
    {
        var text = input?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2048)
        {
            return null;
        }

        if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text["webcal://".Length..];
        }
        else if (text.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text["webcals://".Length..];
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && PublicNetworkGuard.IsAllowedUrl(uri) ? uri : null;
    }

    public async Task<string> FetchAsync(Uri url, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        try
        {
            return await FollowAsync(url, deadline.Token);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException(ProviderFailureKind.Transient, "The calendar link could not be reached.");
        }
    }

    private async Task<string> FollowAsync(Uri start, CancellationToken cancellationToken)
    {
        var current = start;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!PublicNetworkGuard.IsAllowedUrl(current))
            {
                throw new ProviderException(ProviderFailureKind.Rejected, "The calendar link is not allowed.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("Accept", "text/calendar, text/plain;q=0.5, */*;q=0.1");
            request.Headers.TryAddWithoutValidation("User-Agent", "Framily-Calendar-Import");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location;
                if (location is null || hop == MaxRedirects)
                {
                    throw new ProviderException(ProviderFailureKind.Rejected, "The calendar link redirects too often.");
                }

                var target = location.IsAbsoluteUri ? location : new Uri(current, location);
                current = Normalize(target.ToString()) ?? throw new ProviderException(ProviderFailureKind.Rejected, "The calendar link redirects somewhere that is not allowed.");
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new ProviderException(
                    status >= 500 ? ProviderFailureKind.Transient : ProviderFailureKind.Rejected,
                    $"The calendar link answered {status}.");
            }

            return await ReadLimitedAsync(response, cancellationToken);
        }

        throw new ProviderException(ProviderFailureKind.Rejected, "The calendar link redirects too often.");
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > MaxBytes)
        {
            throw new ProviderException(ProviderFailureKind.Rejected, "The calendar is too large.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                throw new ProviderException(ProviderFailureKind.Rejected, "The calendar is too large.");
            }

            buffer.Write(chunk, 0, read);
        }

        var text = new UTF8Encoding(false).GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('﻿', ' ', '\r', '\n', '\t');
        if (!text.StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProviderException(ProviderFailureKind.Rejected, "The link does not point to a calendar.");
        }

        return text;
    }
}
