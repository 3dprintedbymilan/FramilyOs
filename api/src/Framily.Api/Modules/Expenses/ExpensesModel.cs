using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Expenses;

public static class ExpenseRules
{
    public const string ModuleKey = "expenses";
    public const int MaxDescriptionLength = 120;
    public const int MaxNoteLength = 200;
    public const long MaxAmountMinor = 1_000_000_000;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const string FormerMemberName = "Former member";
    public static readonly DateOnly EarliestDate = new(2000, 1, 1);
    public const int MaxDaysAhead = 1;

    public static class Types
    {
        public const string ExpenseAdded = "expense.added";
        public const string SettlementRecorded = "settlement.recorded";
    }
}

public enum SplitType
{
    Equal = 0,
    Percentage = 1,
    Exact = 2,
}

public sealed class Expense
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? CreatedById { get; set; }
    public Guid? PaidById { get; set; }
    public string Description { get; set; } = "";
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "";
    public DateOnly Date { get; set; }
    public SplitType SplitType { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public List<ExpenseShare> Shares { get; init; } = [];
}

public sealed class ExpenseShare
{
    public Guid Id { get; init; }
    public Guid ExpenseId { get; init; }
    public Guid? UserId { get; set; }
    public long AmountMinor { get; set; }
    public int? PercentBasisPoints { get; set; }
}

public sealed class Settlement
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? FromUserId { get; set; }
    public Guid? ToUserId { get; set; }
    public Guid? CreatedById { get; set; }
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "";
    public DateOnly Date { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class ExpenseConfiguration : IEntityTypeConfiguration<Expense>
{
    public void Configure(EntityTypeBuilder<Expense> builder)
    {
        builder.ToTable("expenses", table =>
        {
            table.HasCheckConstraint("CK_expenses_amount_positive", "\"AmountMinor\" > 0");
        });
        builder.HasKey(expense => expense.Id);
        builder.Property(expense => expense.Description).HasMaxLength(ExpenseRules.MaxDescriptionLength).IsRequired();
        builder.Property(expense => expense.Currency).HasMaxLength(3).IsRequired();
        builder.Property(expense => expense.Date).HasColumnType("date");
        builder.Property(expense => expense.SplitType).HasConversion<string>().HasMaxLength(16);
        builder.HasOne<Space>().WithMany().HasForeignKey(expense => expense.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(expense => expense.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(expense => expense.PaidById).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(expense => expense.Shares).WithOne().HasForeignKey(share => share.ExpenseId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(expense => new { expense.SpaceId, expense.Date, expense.CreatedAt, expense.Id }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(expense => expense.CreatedById);
        builder.HasIndex(expense => expense.PaidById);
    }
}

public sealed class ExpenseShareConfiguration : IEntityTypeConfiguration<ExpenseShare>
{
    public void Configure(EntityTypeBuilder<ExpenseShare> builder)
    {
        builder.ToTable("expense_shares", table =>
        {
            table.HasCheckConstraint("CK_expense_shares_amount_not_negative", "\"AmountMinor\" >= 0");
        });
        builder.HasKey(share => share.Id);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(share => share.UserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(share => share.ExpenseId);
        builder.HasIndex(share => share.UserId);
    }
}

public sealed class SettlementConfiguration : IEntityTypeConfiguration<Settlement>
{
    public void Configure(EntityTypeBuilder<Settlement> builder)
    {
        builder.ToTable("settlements", table =>
        {
            table.HasCheckConstraint("CK_settlements_amount_positive", "\"AmountMinor\" > 0");
        });
        builder.HasKey(settlement => settlement.Id);
        builder.Property(settlement => settlement.Currency).HasMaxLength(3).IsRequired();
        builder.Property(settlement => settlement.Note).HasMaxLength(ExpenseRules.MaxNoteLength);
        builder.Property(settlement => settlement.Date).HasColumnType("date");
        builder.HasOne<Space>().WithMany().HasForeignKey(settlement => settlement.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(settlement => settlement.FromUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(settlement => settlement.ToUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(settlement => settlement.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(settlement => new { settlement.SpaceId, settlement.Date, settlement.CreatedAt, settlement.Id }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(settlement => settlement.FromUserId);
        builder.HasIndex(settlement => settlement.ToUserId);
        builder.HasIndex(settlement => settlement.CreatedById);
    }
}
