using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Framily.Api.Modules.Spaces;

namespace Framily.Api.Tests;

public enum Access
{
    Anonymous,
    SignedIn,
    OwnResource,
    Space,
}

public sealed record RouteRule(string Method, string Pattern, Access Access, string Note = "")
{
    public static readonly string[] ResourceParameters = ["postId", "commentId", "eventId", "mediaId", "albumId", "inviteId", "userId", "expenseId", "settlementId", "pollId", "optionId", "quoteId", "dateId", "listId", "itemId", "entryId", "noteId", "ideaId", "tripId", "bookingId", "itineraryItemId", "restaurantId", "festivalId", "actId"];

    public SpaceRole MinRole { get; init; } = SpaceRole.Member;

    public string? Module { get; init; }

    public Func<object?>? Body { get; init; }

    public bool RateLimited { get; init; }

    public bool Optional { get; init; }

    public bool CoupleOnly { get; init; }

    public string Key => $"{Method} {Pattern}";

    public bool HasResourceParameter => ResourceParameters.Any(name => Pattern.Contains("{" + name + "}", StringComparison.Ordinal));

    public string BuildUrl(RouteIds ids) =>
        Regex.Replace(Pattern, @"\{(\w+)\}", match => ids.Get(match.Groups[1].Value));

    public HttpRequestMessage BuildRequest(RouteIds ids)
    {
        var request = new HttpRequestMessage(new HttpMethod(Method), BuildUrl(ids));
        if (Body is not null)
        {
            request.Content = JsonContent.Create(Body());
        }

        return request;
    }

    public override string ToString() => Key;
}

public sealed class RouteIds
{
    private readonly Dictionary<string, string> values = [];

    public RouteIds With(string name, Guid value)
    {
        values[name] = value.ToString();
        return this;
    }

    public RouteIds Copy()
    {
        var copy = new RouteIds();
        foreach (var (name, value) in values)
        {
            copy.values[name] = value;
        }

        return copy;
    }

    public string Get(string name)
    {
        if (values.TryGetValue(name, out var value))
        {
            return value;
        }

        return name switch
        {
            "emoji" => Uri.EscapeDataString("\U0001F44D"),
            "key" => "feed",
            "code" => "dummy-code",
            "documentName" => "v1",
            _ => Guid.NewGuid().ToString(),
        };
    }
}

/// <summary>
/// Every HTTP endpoint of the API must have exactly one rule here. RouteSecurityTests compares this list with the
/// endpoints that ASP.NET Core actually registered, so adding an endpoint without a rule fails the build.
/// Patterns are written without route constraints (":guid") and without a trailing slash.
/// </summary>
public static class RouteRegistry
{
    private const string SpacePrefix = "/api/spaces/{id}";

    public static readonly IReadOnlyList<RouteRule> All = Build();

    public static string Normalize(string rawPattern)
    {
        var withoutConstraints = Regex.Replace(rawPattern, @"\{(\*?\w+)(:[^}]*)?\}", "{$1}");
        var trimmed = withoutConstraints.TrimEnd('/');
        return trimmed.Length == 0 ? "/" : trimmed;
    }

    private static RouteRule Anonymous(string method, string pattern, string why, bool rateLimited = false, bool optional = false, Func<object?>? body = null) =>
        new(method, pattern, Access.Anonymous, why) { RateLimited = rateLimited, Optional = optional, Body = body };

    private static RouteRule SignedIn(string method, string pattern, Func<object?>? body = null) =>
        new(method, pattern, Access.SignedIn) { Body = body };

    private static RouteRule Own(string method, string pattern, Func<object?>? body = null) =>
        new(method, pattern, Access.OwnResource) { Body = body };

    private static RouteRule InSpace(
        string method, string suffix, SpaceRole role = SpaceRole.Member, string? module = null, Func<object?>? body = null) =>
        new(method, SpacePrefix + suffix, Access.Space) { MinRole = role, Module = module, Body = body };

    private static object? Text() => new { text = "text" };

    private static object? Event() => new { title = "Dummy", startsAt = DateTimeOffset.UtcNow.AddDays(3), timeZone = "Europe/Brussels" };

    private static List<RouteRule> Build() =>
    [
        Anonymous("GET", "/health", "Liveness probe for the platform; returns no data."),
        Anonymous("GET", "/health/ready", "Readiness probe for the platform; reports only healthy or unhealthy."),
        Anonymous("GET", "/api/modules", "Static list of module names, needed before sign-in; no tenant data."),
        Anonymous("GET", "/openapi/{documentName}.json", "OpenAPI document; only mapped in the Development environment.", optional: true),
        Anonymous("POST", "/api/accounts/register", "Registration is how an account starts; gated by an invitation code.", rateLimited: true, body: () => new { email = "a@b.test" }),
        Anonymous("POST", "/api/accounts/login", "Sign-in cannot require being signed in.", rateLimited: true, body: () => new { email = "a@b.test", password = "x" }),
        Anonymous("POST", "/api/accounts/email/confirm", "Link from the confirmation mail; secured by an unguessable token.", rateLimited: true, body: () => new { userId = Guid.NewGuid(), token = "x" }),
        Anonymous("POST", "/api/accounts/email/resend", "Resend confirmation; always answers 202 so it does not reveal accounts.", rateLimited: true, body: () => new { email = "a@b.test" }),
        Anonymous("POST", "/api/accounts/password/forgot", "Password reset request; always answers 202 so it does not reveal accounts.", rateLimited: true, body: () => new { email = "a@b.test" }),
        Anonymous("POST", "/api/accounts/password/reset", "Link from the reset mail; secured by an unguessable token.", rateLimited: true, body: () => new { email = "a@b.test", token = "x", newPassword = "x" }),
        Anonymous("GET", "/api/spaces/invites/{code}", "Invite preview shown before sign-in; the 18-byte random code is the capability; only space name, type, member count and inviter name are returned.", rateLimited: true),

        Anonymous("GET", "/api/calendar/feed/{token}.ics", "Calendar subscription feed for Apple, Google and Outlook, which cannot send cookies; the 32-byte random token is the credential, only its SHA-256 hash is stored, unknown or revoked tokens answer a bare 404.", rateLimited: true),

        Anonymous("GET", "/api/calendar/connections/{provider}/callback", "OAuth callback of Google and Microsoft; the browser returns here from the provider with a single-use, 10 minute state that is bound to the user and checked against the current session cookie; every failure only redirects to /profile?calendar=error and reveals nothing.", rateLimited: true),

        SignedIn("POST", "/api/accounts/logout"),
        SignedIn("GET", "/api/accounts/me"),
        SignedIn("PUT", "/api/accounts/me", () => new { displayName = "Name" }),
        SignedIn("DELETE", "/api/accounts/me", () => new { password = "wrong" }),
        SignedIn("GET", "/api/accounts/me/export"),
        SignedIn("POST", "/api/accounts/me/avatar/upload-url", () => new { contentType = "image/png", sizeBytes = 100 }),
        SignedIn("PUT", "/api/accounts/me/avatar", () => new { key = "x" }),
        SignedIn("POST", "/api/accounts/invites", () => new { maxUses = 1 }),
        SignedIn("GET", "/api/accounts/invites"),
        Own("DELETE", "/api/accounts/invites/{id}"),
        SignedIn("POST", "/api/spaces", () => new { name = "Space", type = "Friends" }),
        SignedIn("GET", "/api/spaces"),
        new RouteRule("POST", "/api/spaces/invites/{code}/join", Access.SignedIn) { RateLimited = true },
        SignedIn("GET", "/api/feed/updates"),
        SignedIn("GET", "/api/events/upcoming"),
        SignedIn("GET", "/api/me/calendar"),
        SignedIn("GET", "/api/me/calendar/busy"),
        SignedIn("GET", "/api/calendar/connections"),
        SignedIn("POST", "/api/calendar/connections/{provider}/start"),
        SignedIn("POST", "/api/calendar/connections/icloud", () => new { appleId = "a@b.test", appPassword = "abcd-efgh-ijkl-mnop" }),
        SignedIn("POST", "/api/calendar/connections/ics", () => new { url = "https://example.com/a.ics", name = "Dummy" }),
        Own("GET", "/api/calendar/connections/{id}/calendars"),
        Own("PUT", "/api/calendar/connections/{id}", () => new { syncEvents = true, syncDates = true, showBusy = false }),
        Own("DELETE", "/api/calendar/connections/{id}"),
        Own("POST", "/api/calendar/connections/{id}/sync"),
        SignedIn("GET", "/api/me/calendar-feed"),
        SignedIn("POST", "/api/me/calendar-feed"),
        SignedIn("DELETE", "/api/me/calendar-feed"),
        SignedIn("GET", "/api/notifications"),
        SignedIn("GET", "/api/notifications/unread-count"),
        SignedIn("POST", "/api/notifications/read-all"),
        Own("POST", "/api/notifications/{id}/read"),
        Own("DELETE", "/api/notifications/{id}"),
        SignedIn("GET", "/api/me/notification-preferences"),
        SignedIn("PUT", "/api/me/notification-preferences", () => new { quietHours = new { enabled = false, start = "22:00", end = "07:00", timeZone = "UTC" } }),
        SignedIn("GET", "/api/push/public-key"),
        SignedIn("GET", "/api/me/push-subscriptions"),
        SignedIn("POST", "/api/me/push-subscriptions", () => new { endpoint = "https://push.example.test/a", keys = new { p256dh = "x", auth = "x" } }),
        Own("DELETE", "/api/me/push-subscriptions/{id}"),
        Own("POST", "/api/me/push-subscriptions/{id}/test"),

        InSpace("GET", ""),
        InSpace("GET", "/modules"),
        InSpace("GET", "/members"),
        InSpace("POST", "/leave"),
        InSpace("PUT", "", SpaceRole.Admin, body: () => new { name = "Renamed" }),
        InSpace("PUT", "/modules/{key}", SpaceRole.Admin, body: () => new { enabled = true }),
        InSpace("POST", "/invites", SpaceRole.Admin, body: () => new { maxUses = 1, expiresInDays = 1 }),
        InSpace("GET", "/invites", SpaceRole.Admin),
        InSpace("DELETE", "/invites/{inviteId}", SpaceRole.Admin),
        InSpace("DELETE", "/members/{userId}", SpaceRole.Admin),
        InSpace("PUT", "/members/{userId}/role", SpaceRole.Owner, body: () => new { role = "Member" }),
        InSpace("POST", "/transfer-ownership", SpaceRole.Owner, body: () => new { userId = Guid.NewGuid() }),
        InSpace("POST", "/media/upload-url", body: () => new { contentType = "image/jpeg", sizeBytes = 1024 }),

        InSpace("POST", "/feed/posts", module: "feed", body: Text),
        InSpace("GET", "/feed/posts", module: "feed"),
        InSpace("GET", "/feed/posts/{postId}", module: "feed"),
        InSpace("PUT", "/feed/posts/{postId}", module: "feed", body: Text),
        InSpace("DELETE", "/feed/posts/{postId}", module: "feed"),
        InSpace("POST", "/feed/posts/{postId}/comments", module: "feed", body: Text),
        InSpace("GET", "/feed/posts/{postId}/comments", module: "feed"),
        InSpace("PUT", "/feed/comments/{commentId}", module: "feed", body: Text),
        InSpace("DELETE", "/feed/comments/{commentId}", module: "feed"),
        InSpace("PUT", "/feed/posts/{postId}/reactions/{emoji}", module: "feed"),
        InSpace("DELETE", "/feed/posts/{postId}/reactions/{emoji}", module: "feed"),
        InSpace("PUT", "/feed/comments/{commentId}/reactions/{emoji}", module: "feed"),
        InSpace("DELETE", "/feed/comments/{commentId}/reactions/{emoji}", module: "feed"),

        InSpace("POST", "/events", module: "events", body: Event),
        InSpace("GET", "/events", module: "events"),
        InSpace("GET", "/events/{eventId}", module: "events"),
        InSpace("PUT", "/events/{eventId}", module: "events", body: Event),
        InSpace("DELETE", "/events/{eventId}", module: "events"),
        InSpace("PUT", "/events/{eventId}/rsvp", module: "events", body: () => new { status = "Going" }),
        InSpace("DELETE", "/events/{eventId}/rsvp", module: "events"),
        InSpace("GET", "/events/{eventId}/attendees", module: "events"),
        InSpace("DELETE", "/events/{eventId}/attendees/{userId}", module: "events"),
        InSpace("POST", "/events/{eventId}/attendees/{userId}/restore", module: "events"),
        InSpace("GET", "/events/{eventId}/exclusions", module: "events"),

        InSpace("POST", "/memories/media", module: "memories", body: () => new { key = "x", contentType = "image/jpeg", sizeBytes = 1024 }),
        InSpace("GET", "/memories/media", module: "memories"),
        InSpace("GET", "/memories/media/{mediaId}", module: "memories"),
        InSpace("PUT", "/memories/media/{mediaId}", module: "memories", body: () => new { caption = "caption" }),
        InSpace("DELETE", "/memories/media/{mediaId}", module: "memories"),
        InSpace("GET", "/memories/highlights", module: "memories"),
        InSpace("POST", "/memories/media/{mediaId}/removal-request", module: "memories", body: () => new { reason = "reason" }),
        InSpace("POST", "/memories/albums", module: "memories", body: () => new { title = "Album" }),
        InSpace("GET", "/memories/albums", module: "memories"),
        InSpace("GET", "/memories/albums/{albumId}", module: "memories"),
        InSpace("PUT", "/memories/albums/{albumId}", module: "memories", body: () => new { title = "Album" }),
        InSpace("DELETE", "/memories/albums/{albumId}", module: "memories"),

        InSpace("POST", "/expenses", module: "expenses", body: ExpenseBody),
        InSpace("GET", "/expenses", module: "expenses"),
        InSpace("GET", "/expenses/{expenseId}", module: "expenses"),
        InSpace("PUT", "/expenses/{expenseId}", module: "expenses", body: ExpenseBody),
        InSpace("DELETE", "/expenses/{expenseId}", module: "expenses"),
        InSpace("POST", "/settlements", module: "expenses", body: SettlementBody),
        InSpace("GET", "/settlements", module: "expenses"),
        InSpace("DELETE", "/settlements/{settlementId}", module: "expenses"),
        InSpace("GET", "/balances", module: "expenses"),

        InSpace("POST", "/polls", module: "polls", body: PollBody),
        InSpace("GET", "/polls", module: "polls"),
        InSpace("GET", "/polls/{pollId}", module: "polls"),
        InSpace("PUT", "/polls/{pollId}", module: "polls", body: () => new { question = "Dummy?", description = "d", allowAddOptions = true }),
        InSpace("DELETE", "/polls/{pollId}", module: "polls"),
        InSpace("POST", "/polls/{pollId}/options", module: "polls", body: () => new { text = "Another option" }),
        InSpace("DELETE", "/polls/{pollId}/options/{optionId}", module: "polls"),
        InSpace("PUT", "/polls/{pollId}/vote", module: "polls", body: () => new { optionIds = new[] { Guid.NewGuid() } }),
        InSpace("DELETE", "/polls/{pollId}/vote", module: "polls"),
        InSpace("POST", "/polls/{pollId}/close", module: "polls"),
        InSpace("POST", "/polls/{pollId}/reopen", module: "polls"),

        InSpace("POST", "/lists", module: "lists", body: ListBody),
        InSpace("GET", "/lists", module: "lists"),
        InSpace("GET", "/lists/{listId}", module: "lists"),
        InSpace("PUT", "/lists/{listId}", module: "lists", body: () => new { title = "Dummy list", description = "d" }),
        InSpace("POST", "/lists/{listId}/archive", module: "lists"),
        InSpace("POST", "/lists/{listId}/unarchive", module: "lists"),
        InSpace("DELETE", "/lists/{listId}", module: "lists"),
        InSpace("POST", "/lists/{listId}/items", module: "lists", body: ListItemBody),
        InSpace("PUT", "/lists/{listId}/items/{itemId}", module: "lists", body: ListItemBody),
        InSpace("DELETE", "/lists/{listId}/items/{itemId}", module: "lists"),
        InSpace("PUT", "/lists/{listId}/items/{itemId}/done", module: "lists", body: () => new { done = true }),
        InSpace("POST", "/lists/{listId}/items/reorder", module: "lists", body: () => new { itemIds = new[] { Guid.NewGuid() } }),
        InSpace("PUT", "/lists/{listId}/items/{itemId}/reserve", module: "lists"),
        InSpace("DELETE", "/lists/{listId}/items/{itemId}/reserve", module: "lists"),

        InSpace("POST", "/trips", module: "trips", body: TripBody),
        InSpace("GET", "/trips", module: "trips"),
        InSpace("GET", "/trips/{tripId}", module: "trips"),
        InSpace("PUT", "/trips/{tripId}", module: "trips", body: TripBody),
        InSpace("DELETE", "/trips/{tripId}", module: "trips"),
        InSpace("POST", "/trips/{tripId}/cancel", module: "trips"),
        InSpace("PUT", "/trips/{tripId}/participants/{userId}", module: "trips"),
        InSpace("DELETE", "/trips/{tripId}/participants/{userId}", module: "trips"),
        InSpace("GET", "/trips/{tripId}/itinerary", module: "trips"),
        InSpace("POST", "/trips/{tripId}/itinerary", module: "trips", body: ItineraryBody),
        InSpace("POST", "/trips/{tripId}/itinerary/reorder", module: "trips", body: () => new { day = "2030-01-01", itemIds = new[] { Guid.NewGuid() } }),
        InSpace("PUT", "/trips/{tripId}/itinerary/{itineraryItemId}", module: "trips", body: ItineraryBody),
        InSpace("DELETE", "/trips/{tripId}/itinerary/{itineraryItemId}", module: "trips"),
        InSpace("POST", "/trips/{tripId}/bookings", module: "trips", body: BookingBody),
        InSpace("GET", "/trips/{tripId}/bookings", module: "trips"),
        InSpace("GET", "/trips/{tripId}/bookings/{bookingId}", module: "trips"),
        InSpace("PUT", "/trips/{tripId}/bookings/{bookingId}", module: "trips", body: BookingBody),
        InSpace("DELETE", "/trips/{tripId}/bookings/{bookingId}", module: "trips"),
        InSpace("POST", "/trips/{tripId}/bookings/{bookingId}/share-expense", module: "trips"),
        InSpace("GET", "/trips/{tripId}/budget", module: "trips"),
        InSpace("GET", "/trips/{tripId}/packing", module: "trips"),
        InSpace("POST", "/trips/{tripId}/packing", module: "trips", body: () => new { title = "Dummy packing list" }),
        InSpace("POST", "/trips/{tripId}/packing/from-template", module: "trips", body: () => new { template = "beach" }),

        InSpace("POST", "/restaurants", module: "trips", body: RestaurantBody),
        InSpace("GET", "/restaurants", module: "trips"),
        InSpace("GET", "/restaurants/random", module: "trips"),
        InSpace("GET", "/restaurants/{restaurantId}", module: "trips"),
        InSpace("PUT", "/restaurants/{restaurantId}", module: "trips", body: RestaurantBody),
        InSpace("DELETE", "/restaurants/{restaurantId}", module: "trips"),
        InSpace("PUT", "/restaurants/{restaurantId}/visited", module: "trips", body: () => new { rating = 4 }),
        InSpace("PUT", "/restaurants/{restaurantId}/favorite", module: "trips"),
        InSpace("DELETE", "/restaurants/{restaurantId}/favorite", module: "trips"),

        InSpace("POST", "/festivals", module: "trips", body: FestivalBody),
        InSpace("GET", "/festivals", module: "trips"),
        InSpace("GET", "/festivals/{festivalId}", module: "trips"),
        InSpace("PUT", "/festivals/{festivalId}", module: "trips", body: FestivalBody),
        InSpace("DELETE", "/festivals/{festivalId}", module: "trips"),
        InSpace("POST", "/festivals/{festivalId}/acts", module: "trips", body: FestivalActBody),
        InSpace("PUT", "/festivals/{festivalId}/acts/{actId}", module: "trips", body: FestivalActBody),
        InSpace("DELETE", "/festivals/{festivalId}/acts/{actId}", module: "trips"),
        InSpace("PUT", "/festivals/{festivalId}/acts/{actId}/want", module: "trips"),
        InSpace("DELETE", "/festivals/{festivalId}/acts/{actId}/want", module: "trips"),
        InSpace("GET", "/festivals/{festivalId}/schedule", module: "trips"),
        InSpace("GET", "/festivals/{festivalId}/group", module: "trips"),

        InSpace("GET", "/calendar", module: "calendar"),
        InSpace("POST", "/important-dates", module: "calendar", body: DateBody),
        InSpace("GET", "/important-dates", module: "calendar"),
        InSpace("PUT", "/important-dates/{dateId}", module: "calendar", body: DateBody),
        InSpace("DELETE", "/important-dates/{dateId}", module: "calendar"),

        InSpace("POST", "/quotes", module: "quotes", body: QuoteBody),
        InSpace("GET", "/quotes", module: "quotes"),
        InSpace("GET", "/quotes/random", module: "quotes"),
        InSpace("GET", "/quotes/{quoteId}", module: "quotes"),
        InSpace("PUT", "/quotes/{quoteId}", module: "quotes", body: QuoteBody),
        InSpace("DELETE", "/quotes/{quoteId}", module: "quotes"),
        InSpace("PUT", "/quotes/{quoteId}/favorite", module: "quotes"),
        InSpace("DELETE", "/quotes/{quoteId}/favorite", module: "quotes"),

        CoupleRule("GET", ""),
        CoupleRule("PUT", "", () => new { startDate = "2020-05-17", nickname = "Us" }),
        CoupleRule("POST", "/end"),
        CoupleRule("GET", "/overview"),
        CoupleRule("POST", "/timeline", TimelineBody),
        CoupleRule("GET", "/timeline"),
        CoupleRule("GET", "/timeline/{entryId}"),
        CoupleRule("PUT", "/timeline/{entryId}", TimelineBody),
        CoupleRule("DELETE", "/timeline/{entryId}"),
        CoupleRule("POST", "/notes", NoteBody),
        CoupleRule("GET", "/notes"),
        CoupleRule("GET", "/notes/{noteId}"),
        CoupleRule("PUT", "/notes/{noteId}", NoteBody),
        CoupleRule("DELETE", "/notes/{noteId}"),
        CoupleRule("POST", "/date-nights", DateNightBody),
        CoupleRule("GET", "/date-nights"),
        CoupleRule("GET", "/date-nights/random"),
        CoupleRule("GET", "/date-nights/{ideaId}"),
        CoupleRule("PUT", "/date-nights/{ideaId}", DateNightBody),
        CoupleRule("DELETE", "/date-nights/{ideaId}"),
        CoupleRule("POST", "/date-nights/{ideaId}/plan", () => new { startsAt = DateTimeOffset.UtcNow.AddDays(3), timeZone = "Europe/Brussels", durationMinutes = 90 }),
        CoupleRule("POST", "/date-nights/{ideaId}/done", () => new { rating = 4 }),
    ];

    private static RouteRule CoupleRule(string method, string suffix, Func<object?>? body = null) =>
        new(method, SpacePrefix + "/couple" + suffix, Access.Space) { Module = "couple", Body = body, CoupleOnly = true };

    private static object? TimelineBody() => new { title = "First trip", date = "2020-05-17", kind = "Trip" };

    private static object? NoteBody() => new { title = "Dummy", body = "Dummy note", visibility = "Mine" };

    private static object? DateNightBody() => new { title = "Dummy night", notes = "n", location = "l", estimatedCostCents = 2000 };

    private static object? PollBody() =>
        new { question = "Dummy?", kind = "Single", optionType = "Text", options = new[] { new { text = "One" }, new { text = "Two" } } };

    private static object? ListBody() => new { title = "Dummy list", kind = "Checklist" };

    private static object? TripBody() => new { name = "Dummy trip", destination = "Lisbon" };

    private static object? ItineraryBody() => new { day = "2030-01-01", title = "Dummy stop", kind = "Activity" };

    private static object? RestaurantBody() => new { name = "Dummy restaurant", city = "Gent", priceLevel = 2 };

    private static object? FestivalBody() => new { name = "Dummy festival", startDate = "2030-07-01", endDate = "2030-07-03" };

    private static object? FestivalActBody() => new { name = "Dummy act", stage = "Main", startsAt = "2030-07-01T18:00:00Z" };

    private static object? BookingBody() => new { kind = "Hotel", title = "Dummy booking", costCents = 1000 };

    private static object? ListItemBody() => new { text = "Dummy item", dueDate = "2030-01-01" };

    private static object? DateBody() => new { title = "Dummy date", date = "2020-05-17", kind = "Custom", repeatsYearly = true, remindDaysBefore = 1 };

    private static object? QuoteBody() => new { text = "Dummy quote", attributedToName = "Someone" };

    private static object? ExpenseBody()
    {
        var user = Guid.NewGuid();
        return new
        {
            description = "Dummy",
            amountMinor = 1000,
            currency = "EUR",
            date = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            paidByUserId = user,
            split = new { type = "Equal", participants = new[] { new { userId = user } } },
        };
    }

    private static object? SettlementBody() =>
        new { fromUserId = Guid.NewGuid(), toUserId = Guid.NewGuid(), amountMinor = 1000, currency = "EUR" };
}
