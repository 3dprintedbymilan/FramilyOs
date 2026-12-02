using System.Security.Claims;
using System.Text.Json;
using Framily.Api.Modules.Feed;
using Framily.Api.Shared.Notifications;
using Framily.Api.Shared.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Accounts = Framily.Api.Modules.Accounts;

namespace Framily.Api.Modules.Notifications;

public sealed record NotificationView(
    Guid Id,
    string Type,
    Guid? SpaceId,
    string? SpaceName,
    JsonElement Payload,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);

public sealed record NotificationPage(IReadOnlyList<NotificationView> Items, string? NextCursor);

public sealed record UnreadCount(int Count);

public sealed class NotificationsModule : FramilyModule
{
    public override string Name => "Notifications";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<INotificationEmailSender>(provider =>
            provider.GetRequiredService<IOptions<Accounts.SmtpOptions>>().Value.IsConfigured
                ? ActivatorUtilities.CreateInstance<SmtpNotificationEmailSender>(provider)
                : ActivatorUtilities.CreateInstance<LoggingNotificationEmailSender>(provider));
        services.AddScoped<NotificationEmailService>();
        services.AddScoped<NotificationRetentionService>();
        NotificationPreferenceEndpoints.AddServices(services, configuration);
    }

    public override void MapRootEndpoints(IEndpointRouteBuilder app) => NotificationPreferenceEndpoints.Map(app);

    public override void MapEndpoints(RouteGroupBuilder routes)
    {
        var signedIn = routes.MapGroup("").RequireAuthorization();
        signedIn.MapGet("", ListAsync);
        signedIn.MapGet("/unread-count", UnreadCountAsync);
        signedIn.MapPost("/read-all", ReadAllAsync);
        signedIn.MapPost("/{id:guid}/read", ReadAsync);
        signedIn.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static Guid CurrentUserId(HttpContext http) => Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static IQueryable<Notification> Visible(FramilyDbContext db, Guid userId) =>
        db.Notifications.Where(notification => notification.UserId == userId
            && !notification.InAppHidden
            && (notification.SpaceId == null || db.SpaceMembers.Any(member => member.SpaceId == notification.SpaceId && member.UserId == userId)));

    private static IResult NotFound() =>
        Results.Problem("This notification does not exist.", statusCode: StatusCodes.Status404NotFound, title: "not_found",
            extensions: new Dictionary<string, object?> { ["code"] = "not_found" });

    private static async Task<IResult> ListAsync(
        string? cursor, int? limit, bool? unread, HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var query = Visible(db, CurrentUserId(http)).AsNoTracking();
        if (unread == true)
        {
            query = query.Where(notification => notification.ReadAt == null);
        }

        if (cursor is not null)
        {
            if (!FeedCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["cursor"] = ["The cursor is not valid."] });
            }

            query = query.Where(notification => notification.CreatedAt < createdAt || (notification.CreatedAt == createdAt && notification.Id.CompareTo(lastId) < 0));
        }

        var take = FeedCursor.ClampLimit(limit);
        var rows = await query
            .OrderByDescending(notification => notification.CreatedAt)
            .ThenByDescending(notification => notification.Id)
            .Take(take + 1)
            .Select(notification => new
            {
                notification.Id,
                notification.Type,
                notification.SpaceId,
                SpaceName = db.Spaces.Where(space => space.Id == notification.SpaceId).Select(space => space.Name).FirstOrDefault(),
                notification.PayloadJson,
                notification.CreatedAt,
                notification.ReadAt,
            })
            .ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? FeedCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        var items = page
            .Select(row => new NotificationView(
                row.Id, row.Type, row.SpaceId, row.SpaceName, JsonSerializer.Deserialize<JsonElement>(row.PayloadJson), row.CreatedAt, row.ReadAt))
            .ToList();
        return Results.Ok(new NotificationPage(items, next));
    }

    private static async Task<IResult> UnreadCountAsync(HttpContext http, FramilyDbContext db, CancellationToken ct) =>
        Results.Ok(new UnreadCount(await Visible(db, CurrentUserId(http)).CountAsync(notification => notification.ReadAt == null, ct)));

    private static async Task<IResult> ReadAsync(Guid id, HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var visible = Visible(db, CurrentUserId(http)).Where(notification => notification.Id == id);
        if (!await visible.AnyAsync(ct))
        {
            return NotFound();
        }

        var now = clock.GetUtcNow();
        await visible.Where(notification => notification.ReadAt == null).ExecuteUpdateAsync(set => set.SetProperty(notification => notification.ReadAt, now), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ReadAllAsync(HttpContext http, FramilyDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await Visible(db, CurrentUserId(http)).Where(notification => notification.ReadAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(notification => notification.ReadAt, now), ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(Guid id, HttpContext http, FramilyDbContext db, CancellationToken ct)
    {
        var deleted = await Visible(db, CurrentUserId(http)).Where(notification => notification.Id == id).ExecuteDeleteAsync(ct);
        return deleted == 0 ? NotFound() : Results.NoContent();
    }
}
