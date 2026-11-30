using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Shared.Audit;

public sealed class AuditEntry
{
    public Guid Id { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public Guid? ActorUserId { get; init; }
    public Guid? SpaceId { get; init; }
    public required string Action { get; init; }
    public string? TargetType { get; init; }
    public string? TargetId { get; init; }
    public string? DetailsJson { get; init; }
    public string? CorrelationId { get; init; }
}

public sealed record AuditRecord(
    string Action,
    Guid? ActorUserId = null,
    Guid? SpaceId = null,
    string? TargetType = null,
    string? TargetId = null,
    string? DetailsJson = null);

public interface IAuditLog
{
    Task RecordAsync(AuditRecord record, CancellationToken cancellationToken);
}

public sealed class AuditLog(FramilyDbContext db, IHttpContextAccessor httpContextAccessor, TimeProvider clock) : IAuditLog
{
    public async Task RecordAsync(AuditRecord record, CancellationToken cancellationToken)
    {
        var correlationId = httpContextAccessor.HttpContext?.Items[CorrelationIdMiddleware.HeaderName] as string;
        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(),
            OccurredAt = clock.GetUtcNow(),
            ActorUserId = record.ActorUserId,
            SpaceId = record.SpaceId,
            Action = record.Action,
            TargetType = record.TargetType,
            TargetId = record.TargetId,
            DetailsJson = record.DetailsJson,
            CorrelationId = correlationId,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_entries");
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Action).HasMaxLength(100).IsRequired();
        builder.Property(entry => entry.TargetType).HasMaxLength(100);
        builder.Property(entry => entry.TargetId).HasMaxLength(100);
        builder.Property(entry => entry.CorrelationId).HasMaxLength(64);
        builder.Property(entry => entry.DetailsJson).HasColumnType("jsonb");
        builder.HasIndex(entry => new { entry.SpaceId, entry.OccurredAt });
    }
}

public sealed class AppendOnlyAuditInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Verify(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Verify(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Verify(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var tampered = context.ChangeTracker.Entries<AuditEntry>()
            .Any(entry => entry.State is EntityState.Modified or EntityState.Deleted);
        if (tampered)
        {
            throw new InvalidOperationException("Audit entries are append-only.");
        }
    }
}

public static class AuditRegistration
{
    public static IServiceCollection AddFramilyAudit(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IAuditLog, AuditLog>();
        return services;
    }
}
