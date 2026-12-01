using Framily.Api.Modules.Accounts;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Quotes;

public sealed class QuotesPersonalData(FramilyDbContext db) : IPersonalDataSource
{
    public string Name => "Quotes";

    public async Task<object?> ExportAsync(Guid userId, CancellationToken cancellationToken)
    {
        var quotes = await db.Quotes
            .AsNoTracking()
            .Where(quote => quote.DeletedAt == null && (quote.CreatedById == userId || quote.AttributedToUserId == userId))
            .OrderBy(quote => quote.CreatedAt)
            .Select(quote => new
            {
                quote.Id,
                quote.SpaceId,
                quote.Text,
                quote.AttributedToName,
                SaidAboutMe = quote.AttributedToUserId == userId,
                CreatedByMe = quote.CreatedById == userId,
                quote.SaidOn,
                quote.Context,
                quote.CreatedAt,
            })
            .ToListAsync(cancellationToken);
        var favorites = await (
                from favorite in db.QuoteFavorites.AsNoTracking()
                join quote in db.Quotes.AsNoTracking() on favorite.QuoteId equals quote.Id
                where favorite.UserId == userId && quote.DeletedAt == null
                orderby favorite.CreatedAt
                select new { QuoteId = quote.Id, quote.SpaceId, quote.Text, FavoritedAt = favorite.CreatedAt })
            .ToListAsync(cancellationToken);
        return new { Quotes = quotes, Favorites = favorites };
    }

    public async Task DeleteAsync(Guid userId, CancellationToken cancellationToken)
    {
        await db.QuoteFavorites.Where(favorite => favorite.UserId == userId).ExecuteDeleteAsync(cancellationToken);

        var displayName = await db.Users.Where(user => user.Id == userId).Select(user => user.DisplayName).FirstOrDefaultAsync(cancellationToken);
        var lastKnownName = string.IsNullOrWhiteSpace(displayName)
            ? "Former member"
            : displayName.Trim()[..Math.Min(displayName.Trim().Length, QuoteRules.MaxNameLength)];
        await db.Quotes.Where(quote => quote.AttributedToUserId == userId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(quote => quote.AttributedToName, lastKnownName)
                .SetProperty(quote => quote.AttributedToUserId, (Guid?)null), cancellationToken);
        await db.Quotes.Where(quote => quote.CreatedById == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(quote => quote.CreatedById, (Guid?)null), cancellationToken);
    }
}
