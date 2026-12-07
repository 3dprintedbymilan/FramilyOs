using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Calendar;
using Framily.Api.Modules.Calendar.Sync;
using Framily.Api.Modules.Couple;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Framily.Api.Modules.Events;
using Framily.Api.Modules.Expenses;
using Framily.Api.Modules.Feed;
using Framily.Api.Modules.Memories;
using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Polls;
using Framily.Api.Modules.Quotes;
using Framily.Api.Modules.Trips;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Notifications;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Framily.Api.Shared.Persistence;

public sealed class FramilyDbContext(DbContextOptions<FramilyDbContext> options)
    : IdentityDbContext<FramilyUser, IdentityRole<Guid>, Guid>(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<CalendarConnection> CalendarConnections => Set<CalendarConnection>();

    public DbSet<CalendarSyncMap> CalendarSyncMaps => Set<CalendarSyncMap>();

    public DbSet<ExternalEvent> ExternalEvents => Set<ExternalEvent>();

    public DbSet<CalendarOAuthState> CalendarOAuthStates => Set<CalendarOAuthState>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<RegistrationInvite> RegistrationInvites => Set<RegistrationInvite>();

    public DbSet<Space> Spaces => Set<Space>();

    public DbSet<SpaceMember> SpaceMembers => Set<SpaceMember>();

    public DbSet<SpaceModuleSetting> SpaceModuleSettings => Set<SpaceModuleSetting>();

    public DbSet<SpaceInvite> SpaceInvites => Set<SpaceInvite>();

    public DbSet<Post> Posts => Set<Post>();

    public DbSet<PostImage> PostImages => Set<PostImage>();

    public DbSet<Comment> Comments => Set<Comment>();

    public DbSet<Reaction> Reactions => Set<Reaction>();

    public DbSet<Event> Events => Set<Event>();

    public DbSet<EventRsvp> EventRsvps => Set<EventRsvp>();

    public DbSet<EventExclusion> EventExclusions => Set<EventExclusion>();

    public DbSet<MediaItem> MediaItems => Set<MediaItem>();

    public DbSet<Album> Albums => Set<Album>();

    public DbSet<RemovalRequest> RemovalRequests => Set<RemovalRequest>();

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<ExpenseShare> ExpenseShares => Set<ExpenseShare>();

    public DbSet<Settlement> Settlements => Set<Settlement>();

    public DbSet<Poll> Polls => Set<Poll>();

    public DbSet<PollOption> PollOptions => Set<PollOption>();

    public DbSet<PollVote> PollVotes => Set<PollVote>();

    public DbSet<SharedList> Lists => Set<SharedList>();

    public DbSet<SharedListItem> ListItems => Set<SharedListItem>();

    public DbSet<ItemReservation> ListReservations => Set<ItemReservation>();

    public DbSet<Trip> Trips => Set<Trip>();

    public DbSet<TripParticipant> TripParticipants => Set<TripParticipant>();

    public DbSet<ItineraryItem> TripItineraryItems => Set<ItineraryItem>();

    public DbSet<Booking> TripBookings => Set<Booking>();

    public DbSet<Restaurant> Restaurants => Set<Restaurant>();

    public DbSet<RestaurantFavorite> RestaurantFavorites => Set<RestaurantFavorite>();

    public DbSet<Festival> Festivals => Set<Festival>();

    public DbSet<FestivalAct> FestivalActs => Set<FestivalAct>();

    public DbSet<FestivalActWant> FestivalActWants => Set<FestivalActWant>();

    public DbSet<Quote> Quotes => Set<Quote>();

    public DbSet<QuoteFavorite> QuoteFavorites => Set<QuoteFavorite>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<ImportantDate> ImportantDates => Set<ImportantDate>();

    public DbSet<CalendarFeed> CalendarFeeds => Set<CalendarFeed>();

    public DbSet<CalendarReminderLog> CalendarReminderLogs => Set<CalendarReminderLog>();

    public DbSet<CoupleInfo> CoupleInfos => Set<CoupleInfo>();

    public DbSet<CoupleTimelineEntry> CoupleTimelineEntries => Set<CoupleTimelineEntry>();

    public DbSet<CoupleNote> CoupleNotes => Set<CoupleNote>();

    public DbSet<CoupleDateNight> CoupleDateNights => Set<CoupleDateNight>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FramilyDbContext).Assembly);
    }
}

public sealed class FramilyDbContextDesignTimeFactory : IDesignTimeDbContextFactory<FramilyDbContext>
{
    public FramilyDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FramilyDbContext>()
            .UseNpgsql("Host=localhost;Database=framily;Username=postgres;Password=postgres")
            .Options;
        return new FramilyDbContext(options);
    }
}

public static class PersistenceRegistration
{
    public static IServiceCollection AddFramilyPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDataProtection()
            .SetApplicationName("Framily")
            .PersistKeysToDbContext<FramilyDbContext>();
        services.AddSingleton<AppendOnlyAuditInterceptor>();
        services.AddDbContext<FramilyDbContext>((provider, options) => options
            .UseNpgsql(provider.GetRequiredService<IConfiguration>().GetConnectionString("Default")
                ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured."))
            .AddInterceptors(provider.GetRequiredService<AppendOnlyAuditInterceptor>()));
        return services;
    }
}
