using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Framily.Api.Shared.Web;

public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed class ValidationFailure
{
    public Dictionary<string, string[]> Errors { get; } = [];

    public string Code { get; private set; } = "validation_failed";

    private bool coded;

    public bool Any => Errors.Count > 0;

    public void Add(string field, string message, string? code = null)
    {
        Errors[field] = [message];
        if (code is not null && !coded)
        {
            Code = code;
            coded = true;
        }
    }

    public IResult ToResult() =>
        Results.ValidationProblem(Errors, extensions: new Dictionary<string, object?> { ["code"] = Code });

    public static IResult Single(string field, string message, string? code = null)
    {
        var failure = new ValidationFailure();
        failure.Add(field, message, code);
        return failure.ToResult();
    }
}

public static class InputText
{
    public static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    public static bool IsStorable(string? text)
    {
        if (text is null)
        {
            return true;
        }

        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '\0')
            {
                return false;
            }

            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                {
                    return false;
                }

                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}

public static class KeysetCursor
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;

    public static int ClampLimit(int? limit) => Math.Clamp(limit ?? DefaultPageSize, 1, MaxPageSize);

    public static string Encode(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));

    public static string[]? Split(string? cursor, int parts)
    {
        try
        {
            var pieces = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)).Split('.');
            return pieces.Length == parts ? pieces : null;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            return null;
        }
    }

    public static bool TryTicks(string text, out DateTimeOffset value)
    {
        value = default;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks > DateTime.MaxValue.Ticks)
        {
            return false;
        }

        value = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    public static IResult InvalidCursor() => ValidationFailure.Single("cursor", "The cursor is not valid.");
}
