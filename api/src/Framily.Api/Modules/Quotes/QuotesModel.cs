using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Quotes;

public static class QuoteRules
{
    public const string ModuleKey = "quotes";
    public const int MaxTextLength = 500;
    public const int MaxNameLength = 60;
    public const int MaxContextLength = 300;
    public const int MinSearchLength = 2;
    public const int MaxSearchLength = 100;
    public const int MaxDaysAhead = 1;
    public static readonly DateOnly EarliestDate = new(1900, 1, 1);
}

public sealed class Quote
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Text { get; set; } = "";
    public Guid? AttributedToUserId { get; set; }
    public string? AttributedToName { get; set; }
    public DateOnly? SaidOn { get; set; }
    public string? Context { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class QuoteFavorite
{
    public Guid QuoteId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class QuoteConfiguration : IEntityTypeConfiguration<Quote>
{
    public void Configure(EntityTypeBuilder<Quote> builder)
    {
        builder.ToTable("quotes");
        builder.HasKey(quote => quote.Id);
        builder.Property(quote => quote.Text).HasMaxLength(QuoteRules.MaxTextLength).IsRequired();
        builder.Property(quote => quote.AttributedToName).HasMaxLength(QuoteRules.MaxNameLength);
        builder.Property(quote => quote.Context).HasMaxLength(QuoteRules.MaxContextLength);
        builder.Property(quote => quote.SaidOn).HasColumnType("date");
        builder.HasOne<Space>().WithMany().HasForeignKey(quote => quote.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(quote => quote.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(quote => quote.AttributedToUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(quote => new { quote.SpaceId, quote.SaidOn, quote.CreatedAt, quote.Id })
            .IsDescending(false, true, true, true)
            .HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(quote => new { quote.SpaceId, quote.AttributedToUserId }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(quote => quote.CreatedById);
        builder.HasIndex(quote => quote.AttributedToUserId);
    }
}

public sealed class QuoteFavoriteConfiguration : IEntityTypeConfiguration<QuoteFavorite>
{
    public void Configure(EntityTypeBuilder<QuoteFavorite> builder)
    {
        builder.ToTable("quote_favorites");
        builder.HasKey(favorite => new { favorite.QuoteId, favorite.UserId });
        builder.HasOne<Quote>().WithMany().HasForeignKey(favorite => favorite.QuoteId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(favorite => favorite.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(favorite => favorite.UserId);
    }
}
