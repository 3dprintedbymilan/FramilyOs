using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Framily.Api.Modules.Calendar.Sync;

internal static class ProviderHttp
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static HttpRequestMessage Bearer(HttpMethod method, string url, string accessToken, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        }

        return request;
    }

    public static HttpRequestMessage Form(string url, IEnumerable<KeyValuePair<string, string>> fields) =>
        new(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };

    public static async Task<JsonElement> SendAsync(HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException(ProviderFailureKind.Transient, "The provider could not be reached.");
        }

        using (response)
        {
            var text = response.Content is null ? "" : await response.Content.ReadAsStringAsync(cancellationToken);
            JsonElement root = default;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var document = JsonDocument.Parse(text);
                    root = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    root = default;
                }
            }

            if (response.IsSuccessStatusCode)
            {
                return root.ValueKind == JsonValueKind.Undefined ? JsonDocument.Parse("{}").RootElement.Clone() : root;
            }

            throw Failure(response, root);
        }
    }

    private static ProviderException Failure(HttpResponseMessage response, JsonElement body)
    {
        var status = (int)response.StatusCode;
        var code = ErrorCode(body);
        var retry = response.Headers.RetryAfter?.Delta
            ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        var label = $"The provider answered {status}{(code is null ? "" : " " + code)}.";
        if (code == "invalid_grant" || response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return new ProviderException(ProviderFailureKind.Unauthorized, label);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests || (response.StatusCode == HttpStatusCode.Forbidden && code?.Contains("ateLimit", StringComparison.Ordinal) == true))
        {
            return new ProviderException(ProviderFailureKind.RateLimited, label, retry);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden && code is "insufficientPermissions" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT")
        {
            return new ProviderException(ProviderFailureKind.Unauthorized, label);
        }

        if (status >= 500)
        {
            return new ProviderException(ProviderFailureKind.Transient, label, retry);
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Gone => new ProviderException(ProviderFailureKind.DeltaExpired, label),
            HttpStatusCode.NotFound => new ProviderException(ProviderFailureKind.NotFound, label),
            _ => new ProviderException(ProviderFailureKind.Rejected, label),
        };
    }

    private static string? ErrorCode(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("error", out var error))
        {
            return null;
        }

        if (error.ValueKind == JsonValueKind.String)
        {
            return Safe(error.GetString());
        }

        if (error.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (error.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array
            && list.GetArrayLength() > 0 && list[0].TryGetProperty("reason", out var reason))
        {
            return Safe(reason.GetString());
        }

        return error.TryGetProperty("code", out var code) ? Safe(code.ValueKind == JsonValueKind.String ? code.GetString() : code.ToString()) : null;
    }

    private static string? Safe(string? value) =>
        value is { Length: > 0 and <= 60 } && value.All(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '.') ? value : null;

    public static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static JsonElement? Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    public static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    public static DateTimeOffset? Instant(string? value) =>
        value is not null && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;

    public static DateOnly? Day(string? value) =>
        value is not null && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : null;

    public static string DayText(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string InstantText(DateTimeOffset instant) =>
        instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static int ExpiresIn(JsonElement body) =>
        body.TryGetProperty("expires_in", out var value) && value.TryGetInt32(out var seconds) ? seconds : 3600;
}
