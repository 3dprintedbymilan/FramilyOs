namespace Framily.Api.Modules;

public interface IFramilyModule
{
    string Name { get; }

    void ConfigureServices(IServiceCollection services, IConfiguration configuration);

    void MapEndpoints(RouteGroupBuilder routes);

    void MapRootEndpoints(IEndpointRouteBuilder app)
    {
    }
}

public abstract class FramilyModule : IFramilyModule
{
    public abstract string Name { get; }

    public virtual void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
    }

    public virtual void MapEndpoints(RouteGroupBuilder routes)
    {
    }

    public virtual void MapRootEndpoints(IEndpointRouteBuilder app)
    {
    }
}

public static class FramilyModules
{
    public static IReadOnlyList<IFramilyModule> All { get; } =
    [
        new Accounts.AccountsModule(),
        new Spaces.SpacesModule(),
        new Feed.FeedModule(),
        new Events.EventsModule(),
        new Memories.MemoriesModule(),
        new Expenses.ExpensesModule(),
        new Polls.PollsModule(),
        new Lists.ListsModule(),
        new Trips.TripsModule(),
        new Quotes.QuotesModule(),
        new Notifications.NotificationsModule(),
        new Calendar.CalendarModule(),
        new Couple.CoupleModule(),
    ];
}
