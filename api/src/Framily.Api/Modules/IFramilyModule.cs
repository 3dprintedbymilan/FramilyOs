namespace Framily.Api.Modules;

public interface IFramilyModule
{
    string Name { get; }

    void ConfigureServices(IServiceCollection services, IConfiguration configuration);

    void MapEndpoints(RouteGroupBuilder routes);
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
}

public sealed class AccountsModule : FramilyModule { public override string Name => "Accounts"; }
public sealed class SpacesModule : FramilyModule { public override string Name => "Spaces"; }
public sealed class FeedModule : FramilyModule { public override string Name => "Feed"; }
public sealed class EventsModule : FramilyModule { public override string Name => "Events"; }
public sealed class MemoriesModule : FramilyModule { public override string Name => "Memories"; }
public sealed class NotificationsModule : FramilyModule { public override string Name => "Notifications"; }

public static class FramilyModules
{
    public static IReadOnlyList<IFramilyModule> All { get; } =
    [
        new AccountsModule(),
        new SpacesModule(),
        new FeedModule(),
        new EventsModule(),
        new MemoriesModule(),
        new NotificationsModule(),
    ];
}
