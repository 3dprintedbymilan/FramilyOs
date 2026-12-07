using Framily.Api.Modules.Accounts;
using Framily.Api.Modules.Spaces;

namespace Framily.Api.Modules.Trips;

public sealed class TripsModule : FramilyModule
{
    public override string Name => "Trips";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemberAuthors>();
        services.AddScoped<TripViews>();
        services.AddScoped<TripNotifier>();
        services.AddScoped<RestaurantViews>();
        services.AddScoped<FestivalViews>();
        services.AddScoped<Shared.Spaces.ISpaceMemberRemovalHook, TripsMemberRemoval>();
        services.AddScoped<IPersonalDataSource, TripsPersonalData>();
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app)
    {
        var space = app.MapGroup("/api/spaces/{id:guid}").RequireAuthorization();
        space.AddEndpointFilter(new SpaceAccessFilter(SpaceRole.Member, TripRules.ModuleKey));

        TripEndpoints.Map(space);
        ItineraryEndpoints.Map(space);
        BookingEndpoints.Map(space);
        PackingEndpoints.Map(space);
        RestaurantEndpoints.Map(space);
        FestivalEndpoints.Map(space);
    }
}
