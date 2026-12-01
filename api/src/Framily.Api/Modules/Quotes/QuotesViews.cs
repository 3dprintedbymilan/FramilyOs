using System.Globalization;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Quotes;

public sealed record QuoteRequest(string? Text, string? AttributedToName, Guid? AttributedToUserId, string? SaidOn, string? Context);

public sealed record QuoteView(
    Guid Id,
    Guid SpaceId,
    string Text,
    string? AttributedToName,
    MemberAuthor? AttributedTo,
    DateOnly? SaidOn,
    string? Context,
    int FavoriteCount,
    bool FavoritedByMe,
    MemberAuthor CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    bool CanManage);

public static class QuoteCursor
{
    public static string Encode(DateOnly? saidOn, DateTimeOffset createdAt, Guid id) =>
        KeysetCursor.Encode(string.Create(CultureInfo.InvariantCulture, $"{(saidOn is { } date ? date.DayNumber.ToString(CultureInfo.InvariantCulture) : "n")}.{createdAt.UtcTicks}.{id:N}"));

    public static bool TryDecode(string? cursor, out DateOnly? saidOn, out DateTimeOffset createdAt, out Guid id)
    {
        saidOn = null;
        createdAt = default;
        id = default;
        var parts = KeysetCursor.Split(cursor, 3);
        if (parts is null || !KeysetCursor.TryTicks(parts[1], out createdAt) || !Guid.TryParseExact(parts[2], "N", out id))
        {
            return false;
        }

        if (parts[0] == "n")
        {
            return true;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var dayNumber) || dayNumber > DateOnly.MaxValue.DayNumber)
        {
            return false;
        }

        saidOn = DateOnly.FromDayNumber(dayNumber);
        return true;
    }
}

public static class QuoteAccess
{
    public static bool CanManage(Guid? createdById, SpaceMembership membership) =>
        (createdById is not null && createdById == membership.UserId) || membership.Role >= SpaceRole.Admin;
}

public sealed class QuoteViews(FramilyDbContext db, MemberAuthors authors)
{
    public async Task<List<QuoteView>> QuotesAsync(IReadOnlyList<Quote> quotes, SpaceMembership membership, CancellationToken cancellationToken)
    {
        if (quotes.Count == 0)
        {
            return [];
        }

        var ids = quotes.Select(quote => quote.Id).ToList();
        var counts = await db.QuoteFavorites
            .AsNoTracking()
            .Where(favorite => ids.Contains(favorite.QuoteId))
            .GroupBy(favorite => favorite.QuoteId)
            .Select(group => new { QuoteId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.QuoteId, row => row.Count, cancellationToken);
        var mine = (await db.QuoteFavorites
            .AsNoTracking()
            .Where(favorite => favorite.UserId == membership.UserId && ids.Contains(favorite.QuoteId))
            .Select(favorite => favorite.QuoteId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var author = await authors.ResolveAsync(
            membership.SpaceId,
            quotes.SelectMany(quote => new[] { quote.CreatedById, quote.AttributedToUserId }),
            cancellationToken);

        return quotes.Select(quote => new QuoteView(
            quote.Id,
            quote.SpaceId,
            quote.Text,
            quote.AttributedToUserId is null ? quote.AttributedToName : null,
            quote.AttributedToUserId is null ? null : author(quote.AttributedToUserId),
            quote.SaidOn,
            quote.Context,
            counts.GetValueOrDefault(quote.Id),
            mine.Contains(quote.Id),
            author(quote.CreatedById),
            quote.CreatedAt,
            quote.UpdatedAt,
            QuoteAccess.CanManage(quote.CreatedById, membership))).ToList();
    }

    public async Task<QuoteView> QuoteAsync(Quote quote, SpaceMembership membership, CancellationToken cancellationToken) =>
        (await QuotesAsync([quote], membership, cancellationToken))[0];
}
