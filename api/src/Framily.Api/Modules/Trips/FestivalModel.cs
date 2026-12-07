using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Trips;

public static class FestivalRules
{
    public const int MaxNameLength = 100;
    public const int MaxLocationLength = 150;
    public const int MaxNotesLength = 1000;
    public const int MaxActNotesLength = 500;
    public const int MaxStageLength = 60;
    public const int MaxDays = 14;
    public const int MaxPerSpace = 20;
    public const int MaxActsPerFestival = 400;
    public const int DefaultActMinutes = 60;
    public const int MaxActHours = 24;
}

public sealed class Festival
{
    public Guid Id { get; init; }
    public Guid SpaceId { get; init; }
    public Guid? TripId { get; set; }
    public Guid? CreatedById { get; set; }
    public string Name { get; set; } = "";
    public string? Location { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public string? Url { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class FestivalAct
{
    public Guid Id { get; init; }
    public Guid FestivalId { get; init; }
    public Guid? CreatedById { get; set; }
    public string Name { get; set; } = "";
    public string? Stage { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class FestivalActWant
{
    public Guid ActId { get; init; }
    public Guid UserId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class FestivalConfiguration : IEntityTypeConfiguration<Festival>
{
    public void Configure(EntityTypeBuilder<Festival> builder)
    {
        builder.ToTable("festivals");
        builder.HasKey(festival => festival.Id);
        builder.Property(festival => festival.Name).HasMaxLength(FestivalRules.MaxNameLength).IsRequired();
        builder.Property(festival => festival.Location).HasMaxLength(FestivalRules.MaxLocationLength);
        builder.Property(festival => festival.Url).HasMaxLength(TripRules.MaxUrlLength);
        builder.Property(festival => festival.Notes).HasMaxLength(FestivalRules.MaxNotesLength);
        builder.Property(festival => festival.StartDate).HasColumnType("date");
        builder.Property(festival => festival.EndDate).HasColumnType("date");
        builder.HasOne<Space>().WithMany().HasForeignKey(festival => festival.SpaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Trip>().WithMany().HasForeignKey(festival => festival.TripId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(festival => festival.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(festival => new { festival.SpaceId, festival.StartDate, festival.Id }).HasFilter("\"DeletedAt\" IS NULL");
        builder.HasIndex(festival => festival.CreatedById);
        builder.HasIndex(festival => festival.TripId);
    }
}

public sealed class FestivalActConfiguration : IEntityTypeConfiguration<FestivalAct>
{
    public void Configure(EntityTypeBuilder<FestivalAct> builder)
    {
        builder.ToTable("festival_acts");
        builder.HasKey(act => act.Id);
        builder.Property(act => act.Name).HasMaxLength(FestivalRules.MaxNameLength).IsRequired();
        builder.Property(act => act.Stage).HasMaxLength(FestivalRules.MaxStageLength);
        builder.Property(act => act.Notes).HasMaxLength(FestivalRules.MaxActNotesLength);
        builder.HasOne<Festival>().WithMany().HasForeignKey(act => act.FestivalId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(act => act.CreatedById).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(act => new { act.FestivalId, act.StartsAt, act.Id });
        builder.HasIndex(act => act.CreatedById);
    }
}

public sealed class FestivalActWantConfiguration : IEntityTypeConfiguration<FestivalActWant>
{
    public void Configure(EntityTypeBuilder<FestivalActWant> builder)
    {
        builder.ToTable("festival_act_wants");
        builder.HasKey(want => new { want.ActId, want.UserId });
        builder.HasOne<FestivalAct>().WithMany().HasForeignKey(want => want.ActId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(want => want.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(want => want.UserId);
    }
}
