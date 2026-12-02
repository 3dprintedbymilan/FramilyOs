using Framily.Api.Modules.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Framily.Api.Modules.Calendar.Sync;

public static class CalendarSyncRules
{
    public const string Google = "google";
    public const string Microsoft = "microsoft";
    public const string ICloud = "icloud";
    public const string Ics = "ics";
    public const string ConnectionActive = "active";
    public const string ConnectionNeedsReauth = "needs_reauth";
    public const string ConnectionError = "error";
    public const string ReauthNeededType = "calendar.reauth_needed";
    public const string SyncRateLimitPolicy = "calendar-sync-now";
    public const string CallbackRateLimitPolicy = "calendar-sync-callback";
    public const string ExternalCalendarName = "Framily";
    public const int StateLifetimeMinutes = 10;
    public const int MaxBackoffMinutes = 360;
    public const int MaxBusyRangeDays = 62;
    public const int ImportDaysBack = 30;
    public const int ImportDaysAhead = 365;
    public const int ImportMinutes = 15;
    public const int IcsImportMinutes = 30;
    public const int MaxImportCalendars = 50;
    public const int MaxIcsLinksPerUser = 10;
    public const int MaxImportedPerCalendar = 5000;
    public const int MaxImportedTitle = 200;
    public const string IcsCalendarId = "ics";
    public const string FramilyUidSuffix = "@framily";
    public const string ScopeUpgradeReason = "Framily now needs permission to see your existing calendars. Reconnect to continue syncing.";
    public const string LinkRateLimitPolicy = "calendar-link";

    public static readonly string[] Providers = [Google, Microsoft, ICloud, Ics];

    public static bool IsFramilyUid(string? uid) => uid is not null && uid.EndsWith(FramilyUidSuffix, StringComparison.Ordinal);

    public static bool IsKnown(string provider) => Providers.Contains(provider);
}

public sealed class CalendarSyncOptions
{
    public bool Enabled { get; set; } = true;
    public int SyncNowPerMinute { get; set; } = 1;
    public GoogleCredentials Google { get; set; } = new();
    public MicrosoftCredentials Microsoft { get; set; } = new();

    public sealed class GoogleCredentials
    {
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
    }

    public sealed class MicrosoftCredentials
    {
        public string? ClientId { get; set; }
        public string? ClientSecret { get; set; }
        public string Tenant { get; set; } = "common";
    }
}

public sealed class CalendarConnection
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Provider { get; init; }
    public string AccountEmail { get; set; } = "";
    public string ExternalCalendarId { get; set; } = "";
    public string DedicatedCalendarId { get; set; } = "";
    public string? DisplayName { get; set; }
    public bool ImportEvents { get; set; }
    public string[] ImportCalendarIds { get; set; } = [];
    public DateTimeOffset? ImportedAt { get; set; }
    public string Status { get; set; } = CalendarSyncRules.ConnectionActive;
    public DateTimeOffset? LastSyncAt { get; set; }
    public string? LastError { get; set; }
    public bool SyncEvents { get; set; } = true;
    public bool SyncDates { get; set; } = true;
    public bool ShowBusy { get; set; }
    public bool BusyGranted { get; set; }
    public string RefreshTokenProtected { get; set; } = "";
    public string? AccessTokenProtected { get; set; }
    public DateTimeOffset? AccessTokenExpiresAt { get; set; }
    public string? DeltaToken { get; set; }
    public int FailureCount { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class CalendarSyncMap
{
    public Guid ConnectionId { get; init; }
    public required string ItemType { get; init; }
    public Guid ItemId { get; init; }
    public string CalendarId { get; set; } = "";
    public required string ExternalEventId { get; set; }
    public string? ETag { get; set; }
    public string? LastPushedHash { get; set; }
    public DateTimeOffset LastPushedAt { get; set; }
    public DateTimeOffset LastSyncedAt { get; set; }
}

public sealed class ExternalEvent
{
    public Guid Id { get; init; }
    public Guid ConnectionId { get; init; }
    public Guid UserId { get; init; }
    public required string CalendarId { get; init; }
    public required string CalendarName { get; set; }
    public required string ExternalId { get; init; }
    public required string Title { get; set; }
    public string? Location { get; set; }
    public bool AllDay { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class CalendarOAuthState
{
    public Guid Id { get; init; }
    public required string StateHash { get; init; }
    public Guid UserId { get; init; }
    public required string Provider { get; init; }
    public required string CodeVerifierProtected { get; init; }
    public bool ShowBusy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? UsedAt { get; set; }
}

public sealed class CalendarConnectionConfiguration : IEntityTypeConfiguration<CalendarConnection>
{
    public void Configure(EntityTypeBuilder<CalendarConnection> builder)
    {
        builder.ToTable("calendar_connections");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Provider).HasMaxLength(16).IsRequired();
        builder.Property(row => row.AccountEmail).HasMaxLength(320);
        builder.Property(row => row.ExternalCalendarId).HasMaxLength(512);
        builder.Property(row => row.DedicatedCalendarId).HasMaxLength(512);
        builder.Property(row => row.DisplayName).HasMaxLength(120);
        builder.Property(row => row.Status).HasMaxLength(16).IsRequired();
        builder.Property(row => row.LastError).HasMaxLength(200);
        builder.Property(row => row.RefreshTokenProtected).HasMaxLength(4096);
        builder.Property(row => row.AccessTokenProtected).HasMaxLength(8192);
        builder.Property(row => row.DeltaToken).HasMaxLength(4096);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(row => new { row.UserId, row.Provider }).IsUnique().HasFilter("\"Provider\" <> 'ics'");
    }
}

public sealed class CalendarSyncMapConfiguration : IEntityTypeConfiguration<CalendarSyncMap>
{
    public void Configure(EntityTypeBuilder<CalendarSyncMap> builder)
    {
        builder.ToTable("calendar_sync_maps");
        builder.HasKey(row => new { row.ConnectionId, row.ItemType, row.ItemId });
        builder.Property(row => row.ItemType).HasMaxLength(16);
        builder.Property(row => row.ExternalEventId).HasMaxLength(1024).IsRequired();
        builder.Property(row => row.CalendarId).HasMaxLength(512);
        builder.Property(row => row.ETag).HasMaxLength(256);
        builder.Property(row => row.LastPushedHash).HasMaxLength(64);
        builder.HasOne<CalendarConnection>().WithMany().HasForeignKey(row => row.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(row => new { row.ConnectionId, row.ExternalEventId });
    }
}

public sealed class ExternalEventConfiguration : IEntityTypeConfiguration<ExternalEvent>
{
    public void Configure(EntityTypeBuilder<ExternalEvent> builder)
    {
        builder.ToTable("external_events");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.CalendarId).HasMaxLength(512).IsRequired();
        builder.Property(row => row.CalendarName).HasMaxLength(200).IsRequired();
        builder.Property(row => row.ExternalId).HasMaxLength(1024).IsRequired();
        builder.Property(row => row.Title).HasMaxLength(CalendarSyncRules.MaxImportedTitle).IsRequired();
        builder.Property(row => row.Location).HasMaxLength(CalendarSyncRules.MaxImportedTitle);
        builder.HasOne<CalendarConnection>().WithMany().HasForeignKey(row => row.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(row => new { row.ConnectionId, row.CalendarId, row.ExternalId }).IsUnique();
        builder.HasIndex(row => new { row.UserId, row.StartsAt });
    }
}

public sealed class CalendarOAuthStateConfiguration : IEntityTypeConfiguration<CalendarOAuthState>
{
    public void Configure(EntityTypeBuilder<CalendarOAuthState> builder)
    {
        builder.ToTable("calendar_oauth_states");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.StateHash).HasMaxLength(64).IsRequired();
        builder.Property(row => row.Provider).HasMaxLength(16).IsRequired();
        builder.Property(row => row.CodeVerifierProtected).HasMaxLength(1024).IsRequired();
        builder.HasOne<FramilyUser>().WithMany().HasForeignKey(row => row.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(row => row.StateHash).IsUnique();
        builder.HasIndex(row => row.ExpiresAt);
    }
}
