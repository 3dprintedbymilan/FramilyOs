using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Tests;

public sealed class InputValidationTests : SecurityTestBase
{
    private static readonly string[] Payloads =
    [
        "'; DROP TABLE feed_posts; --",
        "Robert'); DROP TABLE users;--",
        "\" OR 1=1 --",
        "<script>alert('x')</script>",
        "<img src=x onerror=alert(1)>",
        "<svg/onload=alert(1)>",
        "{{7*7}} ${7*7} #{7*7}",
        "%s %n %x \\u0000 \\x00",
        "../../etc/passwd",
        "javascript:alert(1)",
    ];

    private static readonly string[] UnicodeSamples =
    [
        "Hello \U0001F44B\U0001F3FD family",
        "\U0001F468‍\U0001F469‍\U0001F467‍\U0001F466",
        "\U0001F3F3️‍\U0001F308 flag",
        "مرحبا بالعالم",
        "‮evil‬ text",
        "zero​width‍joiner",
        "é combining and é precomposed",
        "日本語のテキスト",
        "nbsp inside",
        "tab\tinside",
    ];

    private static object?[] Mutations() =>
    [
        123, -1, 0, long.MaxValue, 1e308, true, false, null, "", " ", new string('x', 5000), "not-a-guid",
        "9999-12-31T23:59:59Z", "0001-01-01T00:00:00Z", "1899-12-31T23:59:59Z", "\u0000", "a\u0000b", Array.Empty<object>(), new { }, new[] { "a" },
        "'; DROP TABLE users;--", "<script>x</script>", "\U0001F3F3️‍\U0001F308", "‮abc", "2026-02-30", "ADMIN", "Going",
    ];

    private static string Describe(object? value) =>
        value switch
        {
            null => "null",
            string text when text.Length > 20 => $"string({text.Length})",
            _ => JsonSerializer.Serialize(value),
        };

    private static async Task<string?> Violation(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync();
        if (status >= 500)
        {
            return $"answered {status}: {Truncate(text)}";
        }

        if (status >= 400 && response.Content.Headers.ContentType?.MediaType != "application/problem+json")
        {
            return $"answered {status} without a problem+json body ({response.Content.Headers.ContentType}): {Truncate(text)}";
        }

        return null;
    }

    private static async Task SweepFields(List<string> failures, HttpClient client, HttpMethod method, string url, Dictionary<string, object?> body)
    {
        foreach (var field in body.Keys.ToList())
        {
            foreach (var value in Mutations())
            {
                var mutated = new Dictionary<string, object?>(body) { [field] = value };
                using var response = await SendRaw(client, method, url, JsonSerializer.Serialize(mutated));
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"{method} {url} with {field}={Describe(value)} {problem}");
                }
            }
        }
    }

    private static string Iso(DateTimeOffset value) => value.ToString("o");

    [Fact]
    public async Task Every_write_endpoint_survives_mutated_fields_with_a_client_error_that_is_a_problem_details()
    {
        var world = await BuildWorld();
        var owner = world.Owner;
        var space = $"/api/spaces/{world.SpaceId}";
        var failures = new List<string>();
        var guid = Guid.NewGuid().ToString();
        var key = $"spaces/{world.SpaceId}/{owner.Id}/{Guid.NewGuid():N}";
        var eventBody = new Dictionary<string, object?>
        {
            ["title"] = "T", ["description"] = "D", ["startsAt"] = Iso(DateTimeOffset.UtcNow.AddDays(3)), ["endsAt"] = Iso(DateTimeOffset.UtcNow.AddDays(4)),
            ["timeZone"] = "Europe/Brussels", ["allDay"] = false, ["location"] = "L", ["capacity"] = 5, ["coverImageKey"] = key, ["rsvpClosed"] = false,
        };
        var accountsOwner = await NewUser();
        var expenseBody = new Dictionary<string, object?>
        {
            ["description"] = "D", ["amountMinor"] = 1000, ["currency"] = "EUR", ["date"] = DateTime.UtcNow.ToString("yyyy-MM-dd"),
            ["paidByUserId"] = owner.Id,
            ["split"] = new { type = "Percentage", participants = new[] { new { userId = owner.Id, percentBasisPoints = 6000, amountMinor = 600 }, new { userId = world.Victim.Id, percentBasisPoints = 4000, amountMinor = 400 } } },
        };
        var settlementBody = new Dictionary<string, object?>
        {
            ["fromUserId"] = owner.Id, ["toUserId"] = world.Victim.Id, ["amountMinor"] = 100, ["currency"] = "EUR",
            ["date"] = DateTime.UtcNow.ToString("yyyy-MM-dd"), ["note"] = "N",
        };

        var pollBody = new Dictionary<string, object?>
        {
            ["question"] = "Q?", ["description"] = "D", ["kind"] = "Multiple", ["optionType"] = "Text",
            ["options"] = new[] { new { text = "One", date = (string?)null }, new { text = "Two", date = (string?)null } },
            ["allowAddOptions"] = true, ["anonymous"] = false, ["closesAt"] = Iso(DateTimeOffset.UtcNow.AddDays(3)),
        };
        var datePollBody = new Dictionary<string, object?>
        {
            ["question"] = "When?", ["kind"] = "Single", ["optionType"] = "Date",
            ["options"] = new[] { new { text = (string?)null, date = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd") }, new { text = (string?)null, date = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd") } },
        };
        var pollUpdateBody = new Dictionary<string, object?>
        {
            ["question"] = "Q?", ["description"] = "D", ["closesAt"] = Iso(DateTimeOffset.UtcNow.AddDays(3)), ["allowAddOptions"] = true,
        };
        var listBody = new Dictionary<string, object?>
        {
            ["title"] = "T", ["description"] = "D", ["kind"] = "Wishlist", ["wishlistOwnerUserId"] = owner.Id,
        };
        var listItemBody = new Dictionary<string, object?>
        {
            ["text"] = "T", ["note"] = "N", ["url"] = "https://example.com/x", ["priceCents"] = 1500, ["currency"] = "EUR",
            ["assigneeUserId"] = null, ["dueDate"] = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd"),
        };
        var tripBody = new Dictionary<string, object?>
        {
            ["name"] = "T", ["destination"] = "D", ["startDate"] = "2030-05-01", ["endDate"] = "2030-05-05", ["description"] = "N",
            ["coverMediaItemId"] = null, ["status"] = "Booked", ["budgetCents"] = 50000, ["currency"] = "EUR", ["participantUserIds"] = new[] { owner.Id },
        };
        var itineraryBody = new Dictionary<string, object?>
        {
            ["day"] = "2030-01-01", ["startTime"] = "09:30", ["endTime"] = "10:30", ["title"] = "T", ["location"] = "L", ["notes"] = "N",
            ["url"] = "https://example.com/x", ["kind"] = "Food",
        };
        var festivalBody = new Dictionary<string, object?>
        {
            ["name"] = "T", ["location"] = "L", ["startDate"] = "2030-07-01", ["endDate"] = "2030-07-03", ["url"] = "https://example.com/x", ["notes"] = "N", ["tripId"] = null,
        };
        var actBody = new Dictionary<string, object?>
        {
            ["name"] = "T", ["stage"] = "S", ["startsAt"] = "2030-07-01T18:00:00Z", ["endsAt"] = "2030-07-01T19:00:00Z", ["notes"] = "N",
        };
        var restaurantBody = new Dictionary<string, object?>
        {
            ["name"] = "T", ["cuisine"] = "C", ["city"] = "G", ["url"] = "https://example.com/x", ["notes"] = "N", ["priceLevel"] = 2, ["tripId"] = null, ["status"] = "Wishlist",
        };
        var bookingBody = new Dictionary<string, object?>
        {
            ["kind"] = "Flight", ["title"] = "T", ["provider"] = "P", ["confirmationCode"] = "ABC123", ["startsAt"] = Iso(DateTimeOffset.UtcNow.AddDays(30)),
            ["endsAt"] = Iso(DateTimeOffset.UtcNow.AddDays(31)), ["location"] = "L", ["url"] = "https://example.com/x", ["costCents"] = 1000,
            ["currency"] = "EUR", ["paidByUserId"] = owner.Id, ["notes"] = "N", ["status"] = "Booked",
        };
        var dateBody = new Dictionary<string, object?>
        {
            ["title"] = "T", ["date"] = "2020-05-17", ["kind"] = "Anniversary", ["repeatsYearly"] = true, ["remindDaysBefore"] = 1, ["notes"] = "N",
        };
        var quoteBody = new Dictionary<string, object?>
        {
            ["text"] = "T", ["attributedToName"] = "N", ["attributedToUserId"] = world.Victim.Id, ["saidOn"] = DateTime.UtcNow.ToString("yyyy-MM-dd"), ["context"] = "C",
        };

        var sweeps = new List<(HttpClient Client, HttpMethod Method, string Url, Dictionary<string, object?> Body)>
        {
            (owner.Client, HttpMethod.Post, space + "/polls", pollBody),
            (owner.Client, HttpMethod.Post, space + "/polls", datePollBody),
            (owner.Client, HttpMethod.Put, $"{space}/polls/{world.PollId}", pollUpdateBody),
            (owner.Client, HttpMethod.Post, $"{space}/polls/{world.PollId}/options", new() { ["text"] = "Extra", ["date"] = "2999-01-01" }),
            (owner.Client, HttpMethod.Put, $"{space}/polls/{world.PollId}/vote", new() { ["optionIds"] = new[] { world.OptionId } }),
            (owner.Client, HttpMethod.Post, space + "/lists", listBody),
            (owner.Client, HttpMethod.Put, $"{space}/lists/{world.ListId}", new() { ["title"] = "T", ["description"] = "D" }),
            (owner.Client, HttpMethod.Post, $"{space}/lists/{world.ListId}/items", listItemBody),
            (owner.Client, HttpMethod.Put, $"{space}/lists/{world.ListId}/items/{world.ItemId}", listItemBody),
            (owner.Client, HttpMethod.Put, $"{space}/lists/{world.ListId}/items/{world.ItemId}/done", new() { ["done"] = true }),
            (owner.Client, HttpMethod.Post, $"{space}/lists/{world.ListId}/items/reorder", new() { ["itemIds"] = new[] { world.ItemId.ToString() } }),
            (owner.Client, HttpMethod.Post, space + "/trips", tripBody),
            (owner.Client, HttpMethod.Put, $"{space}/trips/{world.TripId}", tripBody),
            (owner.Client, HttpMethod.Post, $"{space}/trips/{world.TripId}/itinerary", itineraryBody),
            (owner.Client, HttpMethod.Put, $"{space}/trips/{world.TripId}/itinerary/{world.ItineraryItemId}", itineraryBody),
            (owner.Client, HttpMethod.Post, $"{space}/trips/{world.TripId}/itinerary/reorder", new() { ["day"] = "2030-01-01", ["itemIds"] = new[] { world.ItineraryItemId.ToString() } }),
            (owner.Client, HttpMethod.Post, $"{space}/trips/{world.TripId}/packing", new() { ["title"] = "T" }),
            (owner.Client, HttpMethod.Post, $"{space}/trips/{world.TripId}/packing/from-template", new() { ["template"] = "city", ["title"] = "T" }),
            (owner.Client, HttpMethod.Post, space + "/festivals", festivalBody),
            (owner.Client, HttpMethod.Put, $"{space}/festivals/{world.FestivalId}", festivalBody),
            (owner.Client, HttpMethod.Post, $"{space}/festivals/{world.FestivalId}/acts", actBody),
            (owner.Client, HttpMethod.Put, $"{space}/festivals/{world.FestivalId}/acts/{world.ActId}", actBody),
            (owner.Client, HttpMethod.Post, space + "/restaurants", restaurantBody),
            (owner.Client, HttpMethod.Put, $"{space}/restaurants/{world.RestaurantId}", restaurantBody),
            (owner.Client, HttpMethod.Put, $"{space}/restaurants/{world.RestaurantId}/visited", new() { ["visitedOn"] = DateTime.UtcNow.ToString("yyyy-MM-dd"), ["rating"] = 4 }),
            (owner.Client, HttpMethod.Post, $"{space}/trips/{world.TripId}/bookings", bookingBody),
            (owner.Client, HttpMethod.Put, $"{space}/trips/{world.TripId}/bookings/{world.BookingId}", bookingBody),
            (owner.Client, HttpMethod.Post, $"{space}/trips/{world.TripId}/bookings/{world.BookingId}/share-expense", new() { ["splitAmong"] = new[] { owner.Id, world.Victim.Id } }),
            (owner.Client, HttpMethod.Post, space + "/important-dates", dateBody),
            (owner.Client, HttpMethod.Put, $"{space}/important-dates/{world.DateId}", dateBody),
            (owner.Client, HttpMethod.Post, space + "/quotes", quoteBody),
            (owner.Client, HttpMethod.Put, $"{space}/quotes/{world.QuoteId}", quoteBody),
            (owner.Client, HttpMethod.Post, "/api/spaces", new() { ["name"] = "N", ["type"] = "Friends", ["description"] = "D" }),
            (owner.Client, HttpMethod.Put, space, new() { ["name"] = "N", ["description"] = "D" }),
            (owner.Client, HttpMethod.Post, space + "/invites", new() { ["maxUses"] = 2, ["expiresInDays"] = 2 }),
            (owner.Client, HttpMethod.Put, $"{space}/members/{world.Victim.Id}/role", new() { ["role"] = "Member" }),
            (owner.Client, HttpMethod.Post, space + "/transfer-ownership", new() { ["userId"] = guid }),
            (owner.Client, HttpMethod.Post, space + "/media/upload-url", new() { ["contentType"] = "image/jpeg", ["sizeBytes"] = 100, ["purpose"] = "post" }),
            (owner.Client, HttpMethod.Post, space + "/feed/posts", new() { ["text"] = "t", ["imageKeys"] = new[] { key } }),
            (owner.Client, HttpMethod.Put, $"{space}/feed/posts/{world.PostId}", new() { ["text"] = "t" }),
            (owner.Client, HttpMethod.Post, $"{space}/feed/posts/{world.PostId}/comments", new() { ["text"] = "t" }),
            (owner.Client, HttpMethod.Put, $"{space}/feed/comments/{world.CommentId}", new() { ["text"] = "t" }),
            (owner.Client, HttpMethod.Post, space + "/events", eventBody),
            (owner.Client, HttpMethod.Put, $"{space}/events/{world.EventId}", eventBody),
            (owner.Client, HttpMethod.Put, $"{space}/events/{world.EventId}/rsvp", new() { ["status"] = "Going" }),
            (owner.Client, HttpMethod.Post, space + "/memories/media", new()
            {
                ["key"] = key, ["thumbnailKey"] = null, ["contentType"] = "image/jpeg", ["sizeBytes"] = 100, ["caption"] = "c",
                ["takenAt"] = Iso(DateTimeOffset.UtcNow), ["albumId"] = guid, ["width"] = 10, ["height"] = 10, ["durationSeconds"] = 1.5,
            }),
            (owner.Client, HttpMethod.Put, $"{space}/memories/media/{world.MediaId}", new() { ["caption"] = "c", ["takenAt"] = Iso(DateTimeOffset.UtcNow), ["albumId"] = null }),
            (owner.Client, HttpMethod.Post, $"{space}/memories/media/{world.MediaId}/removal-request", new() { ["reason"] = "r" }),
            (owner.Client, HttpMethod.Post, space + "/memories/albums", new() { ["title"] = "t", ["description"] = "d" }),
            (owner.Client, HttpMethod.Put, $"{space}/memories/albums/{world.AlbumId}", new() { ["title"] = "t", ["description"] = "d", ["coverMediaId"] = null }),
            (owner.Client, HttpMethod.Post, space + "/expenses", expenseBody),
            (owner.Client, HttpMethod.Put, $"{space}/expenses/{world.ExpenseId}", expenseBody),
            (owner.Client, HttpMethod.Post, space + "/settlements", settlementBody),
            (accountsOwner.Client, HttpMethod.Put, "/api/accounts/me", new() { ["displayName"] = "N", ["birthday"] = "1990-01-01", ["locale"] = "en", ["theme"] = "dark", ["emailNotifications"] = true, ["shareBirthday"] = true }),
            (accountsOwner.Client, HttpMethod.Post, "/api/accounts/me/avatar/upload-url", new() { ["contentType"] = "image/png", ["sizeBytes"] = 100 }),
            (accountsOwner.Client, HttpMethod.Put, "/api/accounts/me/avatar", new() { ["key"] = "k" }),
            (accountsOwner.Client, HttpMethod.Post, "/api/accounts/invites", new() { ["maxUses"] = 1 }),
            (accountsOwner.Client, HttpMethod.Delete, "/api/accounts/me", new() { ["password"] = "not the password" }),
            (NewClient(), HttpMethod.Post, "/api/accounts/register", new() { ["email"] = NewEmail(), ["password"] = StrongPassword, ["displayName"] = "N", ["inviteCode"] = BootstrapCode, ["locale"] = "en" }),
            (NewClient(), HttpMethod.Post, "/api/accounts/login", new() { ["email"] = "a@b.test", ["password"] = "x" }),
            (NewClient(), HttpMethod.Post, "/api/accounts/email/confirm", new() { ["userId"] = guid, ["token"] = "t" }),
            (NewClient(), HttpMethod.Post, "/api/accounts/email/resend", new() { ["email"] = "a@b.test" }),
            (NewClient(), HttpMethod.Post, "/api/accounts/password/forgot", new() { ["email"] = "a@b.test" }),
            (NewClient(), HttpMethod.Post, "/api/accounts/password/reset", new() { ["email"] = "a@b.test", ["token"] = "t", ["newPassword"] = "x" }),
            (owner.Client, HttpMethod.Put, space + "/modules/feed", new() { ["enabled"] = true }),
        };

        foreach (var (client, method, url, body) in sweeps)
        {
            await SweepFields(failures, client, method, url, body);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} unexpected responses:{Environment.NewLine}{string.Join(Environment.NewLine, failures.Take(40))}");
    }

    [Fact]
    public async Task Malformed_bodies_get_400_problem_details_on_every_route_that_takes_a_body()
    {
        var world = await BuildWorld();
        var optionalBody = new HashSet<string> { "POST /api/spaces/{id}/invites", "POST /api/spaces/{id}/memories/media/{mediaId}/removal-request", "PUT /api/spaces/{id}/restaurants/{restaurantId}/visited" };
        var bodies = new[] { "", "null", "[]", "\"text\"", "123", "{", "{\"a\":", "not json", "\u0000", "{\"text\":", "[" + new string('[', 5000) };
        var failures = new List<string>();
        var ids = world.Ids();
        foreach (var rule in RouteRegistry.All.Where(rule => rule.Body is not null && rule.Access != Access.Anonymous && rule.Method != "DELETE" && !rule.CoupleOnly))
        {
            foreach (var json in bodies)
            {
                using var response = await SendRaw(world.Owner.Client, new HttpMethod(rule.Method), rule.BuildUrl(ids), json);
                var text = await response.Content.ReadAsStringAsync();
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"{rule.Key} with body '{Truncate(json)}' {problem}");
                }
                else if (!optionalBody.Contains(rule.Key) && response.StatusCode != HttpStatusCode.BadRequest)
                {
                    failures.Add($"{rule.Key} with body '{Truncate(json)}' answered {(int)response.StatusCode} instead of 400: {Truncate(text)}");
                }
            }

            var wrongType = new HttpRequestMessage(new HttpMethod(rule.Method), rule.BuildUrl(ids)) { Content = new StringContent("hello", Encoding.UTF8, "text/plain") };
            using var wrongResponse = await world.Owner.Client.SendAsync(wrongType);
            if (await Violation(wrongResponse) is { } wrongProblem)
            {
                failures.Add($"{rule.Key} with text/plain {wrongProblem}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} unexpected responses:{Environment.NewLine}{string.Join(Environment.NewLine, failures.Take(40))}");
    }

    [Fact]
    public async Task Bodies_on_the_anonymous_endpoints_that_are_malformed_are_rejected_cleanly()
    {
        var failures = new List<string>();
        foreach (var rule in RouteRegistry.All.Where(rule => rule.Access == Access.Anonymous && rule.Body is not null))
        {
            foreach (var json in new[] { "", "null", "[]", "{", "123", "\"x\"" })
            {
                using var response = await SendRaw(NewClient(), new HttpMethod(rule.Method), rule.BuildUrl(new RouteIds()), json);
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"{rule.Key} with '{json}' {problem}");
                }
                else if ((int)response.StatusCode is < 400 or >= 500)
                {
                    failures.Add($"{rule.Key} with '{json}' answered {(int)response.StatusCode}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Malformed_cursors_and_query_values_give_400_problem_details_and_never_500()
    {
        var world = await BuildWorld();
        var space = $"/api/spaces/{world.SpaceId}";
        var paged = new[]
        {
            space + "/feed/posts", $"{space}/feed/posts/{world.PostId}/comments", "/api/feed/updates", space + "/events",
            space + "/memories/media", space + "/memories/albums", "/api/notifications", space + "/polls", space + "/lists", space + "/trips", space + "/restaurants", space + "/festivals",
        };
        var guidN = Guid.NewGuid().ToString("N");
        string Encode(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
        var badCursors = new[]
        {
            "", "!!!", "abc", "====", Encode("garbage"), Encode("1.zzz"), Encode($"-5.{guidN}"), Encode($"99999999999999999999.{guidN}"),
            Encode($"{DateTime.MaxValue.Ticks + 1}.{guidN}"), Encode($"1.2.{guidN}"), Encode($"1.{Guid.NewGuid()}"), new string('A', 5000), "%00", "\u0000", "\U0001F600",
        };
        var goodCursors = new[] { Encode($"0.{guidN}"), Encode($"{DateTime.MaxValue.Ticks}.{guidN}") };
        var failures = new List<string>();

        foreach (var url in paged)
        {
            foreach (var cursor in badCursors)
            {
                using var response = await world.Owner.Client.GetAsync($"{url}?cursor={Uri.EscapeDataString(cursor)}");
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"GET {url} cursor={Describe(cursor)} {problem}");
                }
                else if (response.StatusCode != HttpStatusCode.BadRequest)
                {
                    failures.Add($"GET {url} cursor={Describe(cursor)} answered {(int)response.StatusCode} instead of 400");
                }
            }

            foreach (var cursor in goodCursors)
            {
                using var response = await world.Owner.Client.GetAsync($"{url}?cursor={Uri.EscapeDataString(cursor)}");
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    failures.Add($"GET {url} with the extreme but well-formed cursor {cursor} answered {(int)response.StatusCode}");
                }
            }

            foreach (var limit in new[] { "-1", "0", "1", "50", "51", "999999999999", "2147483647", "2147483648", "abc", "", "1.5", "1e3", "%00", "\U0001F600" })
            {
                using var response = await world.Owner.Client.GetAsync($"{url}?limit={Uri.EscapeDataString(limit)}");
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"GET {url} limit={limit} {problem}");
                }
            }
        }

        var dates = new[] { "0001-01-01T00:00:00Z", "9999-12-31T23:59:59Z", "9999-12-31T23:59:59.9999999+14:00", "not-a-date", "2026-02-30", "1900-01-01", "-1", "", "2026-01-01T00:00:00+25:00" };
        var filtered = new List<string>();
        foreach (var from in dates)
        {
            foreach (var to in dates)
            {
                filtered.Add($"{space}/events?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}");
                filtered.Add($"{space}/memories/media?from={Uri.EscapeDataString(from)}&to={Uri.EscapeDataString(to)}");
            }
        }

        foreach (var order in new[] { "asc", "desc", "DESC", "sideways", "", "1", "\U0001F600" })
        {
            filtered.Add($"{space}/events?order={Uri.EscapeDataString(order)}");
            filtered.Add($"{space}/memories/media?order={Uri.EscapeDataString(order)}");
        }

        foreach (var flag in new[] { "true", "false", "maybe", "1", "", "null" })
        {
            filtered.Add($"{space}/memories/media?unfiled={flag}");
            filtered.Add($"{space}/memories/media?albumId={Uri.EscapeDataString(flag)}");
            filtered.Add($"/api/notifications?unread={flag}");
            filtered.Add($"{space}/memories/albums/{Uri.EscapeDataString(flag)}");
        }

        filtered.Add($"{space}/memories/media?albumId={world.AlbumId}&unfiled=true");
        filtered.Add($"{space}/feed/posts/not-a-guid");
        filtered.Add($"{space}/feed/posts/{world.PostId}/reactions/{Uri.EscapeDataString(new string('x', 3000))}");
        filtered.Add("/api/events/upcoming?limit=-5");
        filtered.Add("/api/events/upcoming?limit=999999999999");
        filtered.Add("/api/spaces/not-a-guid");
        filtered.Add($"/api/spaces/invites/{Uri.EscapeDataString(new string('z', 5000))}");

        foreach (var url in filtered)
        {
            using var response = await world.Owner.Client.GetAsync(url);
            if (await Violation(response) is { } problem)
            {
                failures.Add($"GET {url} {problem}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} unexpected responses:{Environment.NewLine}{string.Join(Environment.NewLine, failures.Take(40))}");
    }

    [Fact]
    public async Task Required_fields_and_ranges_are_enforced_with_a_400_that_names_the_field()
    {
        var world = await BuildWorld();
        var owner = world.Owner;
        var space = $"/api/spaces/{world.SpaceId}";
        var now = DateTimeOffset.UtcNow;
        var cases = new List<(string Label, HttpMethod Method, string Url, string Json, string Field)>
        {
            ("space without name", HttpMethod.Post, "/api/spaces", "{\"type\":\"Friends\"}", "name"),
            ("space name too long", HttpMethod.Post, "/api/spaces", $"{{\"name\":\"{new string('a', 61)}\",\"type\":\"Friends\"}}", "name"),
            ("space unknown type", HttpMethod.Post, "/api/spaces", "{\"name\":\"a\",\"type\":\"Spaceship\"}", "type"),
            ("space numeric type", HttpMethod.Post, "/api/spaces", "{\"name\":\"a\",\"type\":\"2\"}", "type"),
            ("space description too long", HttpMethod.Post, "/api/spaces", $"{{\"name\":\"a\",\"type\":\"Friends\",\"description\":\"{new string('a', 301)}\"}}", "description"),
            ("invite maxUses zero", HttpMethod.Post, space + "/invites", "{\"maxUses\":0}", "maxUses"),
            ("invite maxUses negative", HttpMethod.Post, space + "/invites", "{\"maxUses\":-3}", "maxUses"),
            ("invite maxUses huge", HttpMethod.Post, space + "/invites", "{\"maxUses\":2147483647}", "maxUses"),
            ("invite expiry zero", HttpMethod.Post, space + "/invites", "{\"expiresInDays\":0}", "expiresInDays"),
            ("invite expiry huge", HttpMethod.Post, space + "/invites", "{\"expiresInDays\":36500}", "expiresInDays"),
            ("module without enabled", HttpMethod.Put, space + "/modules/events", "{}", "enabled"),
            ("role unknown", HttpMethod.Put, $"{space}/members/{world.Victim.Id}/role", "{\"role\":\"Owner\"}", "role"),
            ("transfer without user", HttpMethod.Post, space + "/transfer-ownership", "{}", "userId"),
            ("post without text or image", HttpMethod.Post, space + "/feed/posts", "{}", "text"),
            ("post text too long", HttpMethod.Post, space + "/feed/posts", $"{{\"text\":\"{new string('a', 2001)}\"}}", "text"),
            ("post with 5 images", HttpMethod.Post, space + "/feed/posts", "{\"imageKeys\":[\"a\",\"b\",\"c\",\"d\",\"e\"]}", "imageKeys"),
            ("post with 100000 images", HttpMethod.Post, space + "/feed/posts", "{\"imageKeys\":[" + string.Join(",", Enumerable.Repeat("\"a\"", 100_000)) + "]}", "imageKeys"),
            ("comment empty", HttpMethod.Post, $"{space}/feed/posts/{world.PostId}/comments", "{\"text\":\"   \"}", "text"),
            ("comment too long", HttpMethod.Post, $"{space}/feed/posts/{world.PostId}/comments", $"{{\"text\":\"{new string('a', 1001)}\"}}", "text"),
            ("upload url without content type", HttpMethod.Post, space + "/media/upload-url", "{\"sizeBytes\":10}", "contentType"),
            ("upload url zero size", HttpMethod.Post, space + "/media/upload-url", "{\"contentType\":\"image/jpeg\",\"sizeBytes\":0}", "sizeBytes"),
            ("upload url negative size", HttpMethod.Post, space + "/media/upload-url", "{\"contentType\":\"image/jpeg\",\"sizeBytes\":-1}", "sizeBytes"),
            ("upload url huge size", HttpMethod.Post, space + "/media/upload-url", "{\"contentType\":\"image/jpeg\",\"sizeBytes\":9223372036854775807}", "sizeBytes"),
            ("upload url wrong type", HttpMethod.Post, space + "/media/upload-url", "{\"contentType\":\"application/x-msdownload\",\"sizeBytes\":10}", "contentType"),
            ("upload url unknown purpose", HttpMethod.Post, space + "/media/upload-url", "{\"contentType\":\"image/jpeg\",\"sizeBytes\":10,\"purpose\":\"x\"}", "purpose"),
            ("event without title", HttpMethod.Post, space + "/events", $"{{\"startsAt\":\"{now.AddDays(1):o}\",\"timeZone\":\"UTC\"}}", "title"),
            ("event without start", HttpMethod.Post, space + "/events", "{\"title\":\"x\",\"timeZone\":\"UTC\"}", "startsAt"),
            ("event in year 1", HttpMethod.Post, space + "/events", "{\"title\":\"x\",\"timeZone\":\"UTC\",\"startsAt\":\"0001-01-01T00:00:00Z\"}", "startsAt"),
            ("event in 1900", HttpMethod.Post, space + "/events", "{\"title\":\"x\",\"timeZone\":\"UTC\",\"startsAt\":\"1900-01-01T00:00:00Z\"}", "startsAt"),
            ("event ends before start", HttpMethod.Post, space + "/events", $"{{\"title\":\"x\",\"timeZone\":\"UTC\",\"startsAt\":\"{now.AddDays(2):o}\",\"endsAt\":\"{now.AddDays(1):o}\"}}", "endsAt"),
            ("event bad zone", HttpMethod.Post, space + "/events", $"{{\"title\":\"x\",\"timeZone\":\"Mars/Olympus\",\"startsAt\":\"{now.AddDays(1):o}\"}}", "timeZone"),
            ("event zone with newline", HttpMethod.Post, space + "/events", $"{{\"title\":\"x\",\"timeZone\":\"UTC\\n\",\"startsAt\":\"{now.AddDays(1):o}\"}}", "timeZone"),
            ("event capacity zero", HttpMethod.Post, space + "/events", $"{{\"title\":\"x\",\"timeZone\":\"UTC\",\"startsAt\":\"{now.AddDays(1):o}\",\"capacity\":0}}", "capacity"),
            ("event capacity negative", HttpMethod.Post, space + "/events", $"{{\"title\":\"x\",\"timeZone\":\"UTC\",\"startsAt\":\"{now.AddDays(1):o}\",\"capacity\":-5}}", "capacity"),
            ("event capacity huge", HttpMethod.Post, space + "/events", $"{{\"title\":\"x\",\"timeZone\":\"UTC\",\"startsAt\":\"{now.AddDays(1):o}\",\"capacity\":2147483647}}", "capacity"),
            ("event title too long", HttpMethod.Post, space + "/events", $"{{\"title\":\"{new string('a', 121)}\",\"timeZone\":\"UTC\",\"startsAt\":\"{now.AddDays(1):o}\"}}", "title"),
            ("rsvp numeric", HttpMethod.Put, $"{space}/events/{world.EventId}/rsvp", "{\"status\":\"1\"}", "status"),
            ("rsvp unknown", HttpMethod.Put, $"{space}/events/{world.EventId}/rsvp", "{\"status\":\"Perhaps\"}", "status"),
            ("media bad type", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"text/html\",\"sizeBytes\":1}", "contentType"),
            ("media zero size", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"image/jpeg\",\"sizeBytes\":0}", "sizeBytes"),
            ("media huge width", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"image/jpeg\",\"sizeBytes\":1,\"width\":2147483647}", "width"),
            ("media zero height", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"image/jpeg\",\"sizeBytes\":1,\"height\":0}", "height"),
            ("media duration on image", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"image/jpeg\",\"sizeBytes\":1,\"durationSeconds\":5}", "durationSeconds"),
            ("media taken in 1899", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"image/jpeg\",\"sizeBytes\":1,\"takenAt\":\"1899-01-01T00:00:00Z\"}", "takenAt"),
            ("media taken in year 9999", HttpMethod.Post, space + "/memories/media", "{\"key\":\"x\",\"contentType\":\"image/jpeg\",\"sizeBytes\":1,\"takenAt\":\"9999-12-31T23:59:59Z\"}", "takenAt"),
            ("media without key", HttpMethod.Post, space + "/memories/media", "{\"contentType\":\"image/jpeg\",\"sizeBytes\":1}", "key"),
            ("media caption too long", HttpMethod.Put, $"{space}/memories/media/{world.MediaId}", $"{{\"caption\":\"{new string('a', 501)}\"}}", "caption"),
            ("media caption number", HttpMethod.Put, $"{space}/memories/media/{world.MediaId}", "{\"caption\":5}", "caption"),
            ("media takenAt null", HttpMethod.Put, $"{space}/memories/media/{world.MediaId}", "{\"takenAt\":null}", "takenAt"),
            ("media album not a guid", HttpMethod.Put, $"{space}/memories/media/{world.MediaId}", "{\"albumId\":\"x\"}", "albumId"),
            ("removal reason too long", HttpMethod.Post, $"{space}/memories/media/{world.MediaId}/removal-request", $"{{\"reason\":\"{new string('a', 301)}\"}}", "reason"),
            ("album without title", HttpMethod.Post, space + "/memories/albums", "{}", "title"),
            ("album title too long", HttpMethod.Post, space + "/memories/albums", $"{{\"title\":\"{new string('a', 81)}\"}}", "title"),
            ("album title number", HttpMethod.Put, $"{space}/memories/albums/{world.AlbumId}", "{\"title\":5}", "title"),
            ("album cover not in album", HttpMethod.Put, $"{space}/memories/albums/{world.AlbumId}", $"{{\"coverMediaId\":\"{Guid.NewGuid()}\"}}", "coverMediaId"),
            ("important date without title", HttpMethod.Post, space + "/important-dates", "{\"date\":\"2020-05-17\",\"kind\":\"Custom\"}", "title"),
            ("important date title too long", HttpMethod.Post, space + "/important-dates", $"{{\"title\":\"{new string('a', 81)}\",\"date\":\"2020-05-17\",\"kind\":\"Custom\"}}", "title"),
            ("important date bad date", HttpMethod.Post, space + "/important-dates", "{\"title\":\"x\",\"date\":\"2020-02-30\",\"kind\":\"Custom\"}", "date"),
            ("important date in year 1", HttpMethod.Post, space + "/important-dates", "{\"title\":\"x\",\"date\":\"0001-01-01\",\"kind\":\"Custom\"}", "date"),
            ("important date in year 9999", HttpMethod.Post, space + "/important-dates", "{\"title\":\"x\",\"date\":\"9999-12-31\",\"kind\":\"Custom\"}", "date"),
            ("important date numeric kind", HttpMethod.Post, space + "/important-dates", "{\"title\":\"x\",\"date\":\"2020-05-17\",\"kind\":\"1\"}", "kind"),
            ("important date unknown kind", HttpMethod.Post, space + "/important-dates", "{\"title\":\"x\",\"date\":\"2020-05-17\",\"kind\":\"Party\"}", "kind"),
            ("important date reminder 3", HttpMethod.Post, space + "/important-dates", "{\"title\":\"x\",\"date\":\"2020-05-17\",\"kind\":\"Custom\",\"remindDaysBefore\":3}", "remindDaysBefore"),
            ("important date notes too long", HttpMethod.Post, space + "/important-dates", $"{{\"title\":\"x\",\"date\":\"2020-05-17\",\"kind\":\"Custom\",\"notes\":\"{new string('a', 301)}\"}}", "notes"),
            ("calendar bad from", HttpMethod.Get, space + "/calendar?from=2026-02-30", "", "from"),
            ("calendar range too long", HttpMethod.Get, space + "/calendar?from=2026-01-01&to=2026-12-31", "", "to"),
            ("calendar negative range", HttpMethod.Get, space + "/calendar?from=2026-02-01&to=2026-01-01", "", "to"),
            ("profile name empty", HttpMethod.Put, "/api/accounts/me", "{\"displayName\":\" \"}", "displayName"),
            ("profile birthday in year 1", HttpMethod.Put, "/api/accounts/me", "{\"birthday\":\"0001-01-01\"}", "birthday"),
            ("profile birthday in year 9999", HttpMethod.Put, "/api/accounts/me", "{\"birthday\":\"9999-12-31\"}", "birthday"),
            ("profile unknown locale", HttpMethod.Put, "/api/accounts/me", "{\"locale\":\"xx\"}", "locale"),
            ("profile unknown theme", HttpMethod.Put, "/api/accounts/me", "{\"theme\":\"neon\"}", "theme"),
            ("avatar huge size", HttpMethod.Post, "/api/accounts/me/avatar/upload-url", "{\"contentType\":\"image/png\",\"sizeBytes\":9223372036854775807}", "sizeBytes"),
            ("avatar negative size", HttpMethod.Post, "/api/accounts/me/avatar/upload-url", "{\"contentType\":\"image/png\",\"sizeBytes\":-1}", "sizeBytes"),
        };

        var failures = new List<string>();
        foreach (var (label, method, url, json, field) in cases)
        {
            using var response = await SendRaw(owner.Client, method, url, json);
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.BadRequest || response.Content.Headers.ContentType?.MediaType != "application/problem+json")
            {
                failures.Add($"{label}: expected a 400 problem+json but got {(int)response.StatusCode} {response.Content.Headers.ContentType}: {Truncate(text)}");
                continue;
            }

            using var document = JsonDocument.Parse(text);
            var named = document.RootElement.TryGetProperty("errors", out var errors) && errors.TryGetProperty(field, out _)
                || document.RootElement.TryGetProperty("code", out _);
            if (!named)
            {
                failures.Add($"{label}: the 400 does not name {field}: {Truncate(text)}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} unexpected responses:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [Fact]
    public async Task Oversized_input_is_rejected_with_400_and_stores_nothing()
    {
        var world = await BuildWorld();
        var space = $"/api/spaces/{world.SpaceId}";
        var huge = new string('a', 5 * 1024 * 1024);
        var failures = new List<string>();
        var targets = new (HttpMethod Method, string Url, string Json)[]
        {
            (HttpMethod.Post, "/api/spaces", $"{{\"name\":\"{huge}\",\"type\":\"Friends\"}}"),
            (HttpMethod.Post, space + "/feed/posts", $"{{\"text\":\"{huge}\"}}"),
            (HttpMethod.Post, $"{space}/feed/posts/{world.PostId}/comments", $"{{\"text\":\"{huge}\"}}"),
            (HttpMethod.Post, space + "/events", $"{{\"title\":\"{huge}\",\"timeZone\":\"UTC\",\"startsAt\":\"{DateTimeOffset.UtcNow.AddDays(1):o}\"}}"),
            (HttpMethod.Put, $"{space}/memories/media/{world.MediaId}", $"{{\"caption\":\"{huge}\"}}"),
            (HttpMethod.Post, space + "/memories/albums", $"{{\"title\":\"{huge}\"}}"),
            (HttpMethod.Put, "/api/accounts/me", $"{{\"displayName\":\"{huge}\"}}"),
            (HttpMethod.Post, space + "/feed/posts", "{\"text\":" + string.Concat(Enumerable.Repeat("[", 3000)) + "}"),
        };
        foreach (var (method, url, json) in targets)
        {
            using var response = await SendRaw(world.Owner.Client, method, url, json);
            var expected = json.Length > 1024 * 1024 ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.BadRequest;
            if (response.StatusCode != expected)
            {
                failures.Add($"{method} {url} with a {json.Length / 1024} KB body answered {(int)response.StatusCode}, expected {(int)expected}");
            }
        }

        var registered = await SendRaw(NewClient(), HttpMethod.Post, "/api/accounts/register", $"{{\"email\":\"{NewEmail()}\",\"password\":\"{huge}\",\"displayName\":\"x\",\"inviteCode\":\"{BootstrapCode}\"}}");
        if ((int)registered.StatusCode >= 500)
        {
            failures.Add($"register with a 5 MB password answered {(int)registered.StatusCode}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        var posts = await world.Owner.Client.GetFromJsonAsync<JsonElement>(space + "/feed/posts");
        Assert.Equal(1, posts.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Hostile_text_is_stored_as_plain_text_and_returned_escaped_inside_JSON()
    {
        var world = await BuildWorld();
        var owner = world.Owner;
        var space = $"/api/spaces/{world.SpaceId}";
        var failures = new List<string>();

        void Check(string what, JsonElement element, string property, string expected, string raw, HttpResponseMessage lastResponse)
        {
            if (element.GetProperty(property).GetString() != expected)
            {
                failures.Add($"{what}: {property} came back as '{element.GetProperty(property).GetString()}' instead of '{expected}'");
            }

            if (lastResponse is not null
                && (lastResponse.Content.Headers.ContentType?.MediaType != "application/json"
                    || !lastResponse.Headers.TryGetValues("X-Content-Type-Options", out var sniff)
                    || !sniff.Contains("nosniff")))
            {
                failures.Add($"{what}: the response must be application/json with X-Content-Type-Options: nosniff so a browser never renders it as HTML");
            }
        }

        foreach (var payload in Payloads)
        {
            var post = await owner.Client.PostAsJsonAsync(space + "/feed/posts", new { text = payload });
            var raw = await post.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, post.StatusCode);
            var postId = JsonDocument.Parse(raw).RootElement.GetProperty("id").GetGuid();
            Check("post", JsonDocument.Parse(raw).RootElement, "text", payload, raw, post);
            Assert.Equal("application/json", post.Content.Headers.ContentType?.MediaType);

            var comment = await owner.Client.PostAsJsonAsync($"{space}/feed/posts/{postId}/comments", new { text = payload });
            raw = await comment.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
            Check("comment", JsonDocument.Parse(raw).RootElement, "text", payload, raw, comment);

            var created = await owner.Client.PostAsJsonAsync(space + "/events", new { title = payload, description = payload, location = payload, startsAt = DateTimeOffset.UtcNow.AddDays(2), timeZone = "UTC" });
            raw = await created.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var evt = JsonDocument.Parse(raw).RootElement;
            Check("event title", evt, "title", payload, raw, created);
            Check("event description", evt, "description", payload, raw, created);
            Check("event location", evt, "location", payload, raw, created);

            var album = await owner.Client.PostAsJsonAsync(space + "/memories/albums", new { title = payload, description = payload });
            raw = await album.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, album.StatusCode);
            Check("album", JsonDocument.Parse(raw).RootElement, "title", payload, raw, album);

            var caption = await owner.Client.PutAsJsonAsync($"{space}/memories/media/{world.MediaId}", new { caption = payload });
            raw = await caption.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, caption.StatusCode);
            Check("caption", JsonDocument.Parse(raw).RootElement, "caption", payload, raw, caption);

            var poll = await owner.Client.PostAsJsonAsync(space + "/polls", new
            {
                question = payload, description = payload, kind = "Single", optionType = "Text",
                options = new[] { new { text = payload }, new { text = payload + " b" } },
            });
            raw = await poll.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, poll.StatusCode);
            Check("poll", JsonDocument.Parse(raw).RootElement, "question", payload, raw, poll);
            Check("poll option", JsonDocument.Parse(raw).RootElement.GetProperty("options")[0], "text", payload, raw, poll);

            var quote = await owner.Client.PostAsJsonAsync(space + "/quotes", new { text = payload, context = payload, attributedToName = payload });
            raw = await quote.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, quote.StatusCode);
            Check("quote", JsonDocument.Parse(raw).RootElement, "text", payload, raw, quote);
            Check("quote context", JsonDocument.Parse(raw).RootElement, "context", payload, raw, quote);
            Check("quote name", JsonDocument.Parse(raw).RootElement, "attributedToName", payload, raw, quote);

            var list = await owner.Client.PostAsJsonAsync(space + "/lists", new { title = payload, description = payload, kind = "Checklist" });
            raw = await list.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, list.StatusCode);
            Check("list", JsonDocument.Parse(raw).RootElement, "title", payload, raw, list);
            Check("list description", JsonDocument.Parse(raw).RootElement, "description", payload, raw, list);

            var listItem = await owner.Client.PostAsJsonAsync($"{space}/lists/{world.ListId}/items", new { text = payload, note = payload });
            raw = await listItem.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, listItem.StatusCode);
            Check("list item", JsonDocument.Parse(raw).RootElement, "text", payload, raw, listItem);
            Check("list item note", JsonDocument.Parse(raw).RootElement, "note", payload, raw, listItem);

            var name = await owner.Client.PostAsJsonAsync("/api/spaces", new { name = payload, type = "Friends", description = payload });
            raw = await name.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, name.StatusCode);
            Check("space", JsonDocument.Parse(raw).RootElement, "name", payload, raw, name);

            var profile = await world.Member.Client.PutAsJsonAsync("/api/accounts/me", new { displayName = payload });
            raw = await profile.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
            Check("profile", JsonDocument.Parse(raw).RootElement, "displayName", payload, raw, profile);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        foreach (var url in new[] { space + "/feed/posts?limit=50", space + "/events", space + "/memories/albums", "/api/spaces", space + "/members", "/api/feed/updates?limit=50" })
        {
            var listing = await owner.Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, listing.StatusCode);
            var text = await listing.Content.ReadAsStringAsync();
        }

        Assert.NotEmpty(await WithDb(db => db.Users.ToListAsync()));
    }

    private async Task<(TestUser First, TestUser Second, Guid SpaceId)> NewCouple()
    {
        var first = await NewUser();
        var second = await NewUser();
        var spaceId = await CreateSpace(first, "Couple", "Us");
        await JoinSpace(first, spaceId, second);
        return (first, second, spaceId);
    }

    [Fact]
    public async Task Every_couple_write_endpoint_survives_mutated_fields_with_a_client_error_that_is_a_problem_details()
    {
        var (first, second, spaceId) = await NewCouple();
        var couple = $"/api/spaces/{spaceId}/couple";
        var entry = await CreatedBody(first, couple + "/timeline", new { title = "T", date = "2020-05-17", kind = "Trip" });
        var note = await CreatedBody(first, couple + "/notes", new { title = "T", body = "B", visibility = "Mine" });
        var idea = await CreatedBody(first, couple + "/date-nights", new { title = "T" });
        var entryId = entry.GetProperty("id").GetGuid();
        var noteId = note.GetProperty("id").GetGuid();
        var ideaId = idea.GetProperty("id").GetGuid();
        var failures = new List<string>();
        var timelineBody = new Dictionary<string, object?>
        {
            ["title"] = "T", ["body"] = "B", ["date"] = "2020-05-17", ["kind"] = "Trip", ["mediaItemIds"] = new[] { Guid.NewGuid() },
        };
        var noteBody = new Dictionary<string, object?> { ["title"] = "T", ["body"] = "B", ["visibility"] = "Shared" };
        var ideaBody = new Dictionary<string, object?> { ["title"] = "T", ["notes"] = "N", ["location"] = "L", ["estimatedCostCents"] = 1500 };
        var planBody = new Dictionary<string, object?> { ["startsAt"] = Iso(DateTimeOffset.UtcNow.AddDays(3)), ["timeZone"] = "Europe/Brussels", ["durationMinutes"] = 90 };

        var sweeps = new List<(HttpClient Client, HttpMethod Method, string Url, Dictionary<string, object?> Body)>
        {
            (first.Client, HttpMethod.Put, couple, new() { ["startDate"] = "2020-05-17", ["nickname"] = "Us" }),
            (second.Client, HttpMethod.Post, couple + "/timeline", timelineBody),
            (second.Client, HttpMethod.Put, $"{couple}/timeline/{entryId}", timelineBody),
            (first.Client, HttpMethod.Post, couple + "/notes", noteBody),
            (first.Client, HttpMethod.Put, $"{couple}/notes/{noteId}", noteBody),
            (second.Client, HttpMethod.Post, couple + "/date-nights", ideaBody),
            (second.Client, HttpMethod.Put, $"{couple}/date-nights/{ideaId}", ideaBody),
            (first.Client, HttpMethod.Post, $"{couple}/date-nights/{ideaId}/plan", planBody),
            (first.Client, HttpMethod.Post, $"{couple}/date-nights/{ideaId}/done", new() { ["rating"] = 4 }),
        };
        foreach (var (client, method, url, body) in sweeps)
        {
            await SweepFields(failures, client, method, url, body);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} unexpected responses:{Environment.NewLine}{string.Join(Environment.NewLine, failures.Take(40))}");
    }

    [Fact]
    public async Task Malformed_bodies_get_400_problem_details_on_every_couple_route_that_takes_a_body()
    {
        var (first, _, spaceId) = await NewCouple();
        var bodies = new[] { "", "null", "[]", "\"text\"", "123", "{", "{\"a\":", "not json", "\u0000", "[" + new string('[', 5000) };
        var failures = new List<string>();
        var ids = new RouteIds().With("id", spaceId);
        foreach (var rule in RouteRegistry.All.Where(rule => rule.CoupleOnly && rule.Body is not null && rule.Method != "DELETE"))
        {
            foreach (var json in bodies)
            {
                using var response = await SendRaw(first.Client, new HttpMethod(rule.Method), rule.BuildUrl(ids), json);
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"{rule.Key} with body '{Truncate(json)}' {problem}");
                }
                else if (response.StatusCode != HttpStatusCode.BadRequest && response.StatusCode != HttpStatusCode.NotFound)
                {
                    failures.Add($"{rule.Key} with body '{Truncate(json)}' answered {(int)response.StatusCode}");
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Take(40)));
    }

    [Fact]
    public async Task Malformed_cursors_query_values_and_limits_on_the_couple_lists_give_400_never_500()
    {
        var (first, _, spaceId) = await NewCouple();
        var couple = $"/api/spaces/{spaceId}/couple";
        string Encode(string text) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
        var guidN = Guid.NewGuid().ToString("N");
        var badCursors = new[]
        {
            "", "!!!", "abc", "====", Encode("garbage"), Encode("1.zzz"), Encode($"-5.{guidN}"), Encode($"99999999999999999999.{guidN}"),
            Encode($"{DateTime.MaxValue.Ticks + 1}.{guidN}"), Encode($"1.2.{guidN}"), Encode($"1.{Guid.NewGuid()}"), new string('A', 5000), "%00", "\U0001F600",
        };
        var failures = new List<string>();
        foreach (var url in new[] { couple + "/timeline", couple + "/timeline?include=milestones", couple + "/notes" })
        {
            var separator = url.Contains('?') ? "&" : "?";
            foreach (var cursor in badCursors)
            {
                using var response = await first.Client.GetAsync($"{url}{separator}cursor={Uri.EscapeDataString(cursor)}");
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"GET {url} cursor={Describe(cursor)} {problem}");
                }
                else if (response.StatusCode != HttpStatusCode.BadRequest)
                {
                    failures.Add($"GET {url} cursor={Describe(cursor)} answered {(int)response.StatusCode} instead of 400");
                }
            }

            foreach (var limit in new[] { "-1", "0", "1", "50", "51", "999999999999", "2147483648", "abc", "", "1.5", "%00" })
            {
                using var response = await first.Client.GetAsync($"{url}{separator}limit={Uri.EscapeDataString(limit)}");
                if (await Violation(response) is { } problem)
                {
                    failures.Add($"GET {url} limit={limit} {problem}");
                }
            }
        }

        foreach (var url in new[] { couple + "/notes?visibility=", couple + "/notes?visibility=Everyone", couple + "/date-nights?status=1", couple + "/timeline?include=%00" })
        {
            using var response = await first.Client.GetAsync(url);
            if (await Violation(response) is { } problem)
            {
                failures.Add($"GET {url} {problem}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Hostile_text_in_couple_fields_is_stored_and_returned_as_plain_text()
    {
        var (first, second, spaceId) = await NewCouple();
        var couple = $"/api/spaces/{spaceId}/couple";
        var failures = new List<string>();

        void Same(string what, string payload, JsonElement element, string property)
        {
            var actual = element.GetProperty(property).GetString();
            if (actual != payload)
            {
                failures.Add($"{what} changed '{payload}' into '{actual}'");
            }
        }

        foreach (var payload in Payloads.Concat(UnicodeSamples))
        {
            var nickname = payload.Length > 40 ? payload[..40] : payload;
            var info = await first.Client.PutAsJsonAsync(couple, new { startDate = "2020-05-17", nickname });
            if (info.StatusCode == HttpStatusCode.OK)
            {
                Same("nickname", nickname.Trim(), await Body(info), "nickname");
            }
            else
            {
                failures.Add($"nickname '{payload}' answered {(int)info.StatusCode}");
            }

            var entry = await first.Client.PostAsJsonAsync(couple + "/timeline", new { title = payload, body = payload, date = "2020-05-17", kind = "Moment" });
            Assert.Equal(HttpStatusCode.Created, entry.StatusCode);
            var entryBody = await Body(entry);
            Same("timeline title", payload.Trim(), entryBody, "title");
            Same("timeline body", payload.Trim(), entryBody, "body");

            var note = await first.Client.PostAsJsonAsync(couple + "/notes", new { title = payload, body = payload, visibility = "Shared" });
            Assert.Equal(HttpStatusCode.Created, note.StatusCode);
            var noteBody = await Body(note);
            Same("note title", payload.Trim(), noteBody, "title");
            Same("note body", payload.Trim(), noteBody, "body");

            var idea = await second.Client.PostAsJsonAsync(couple + "/date-nights", new { title = payload, notes = payload, location = payload });
            Assert.Equal(HttpStatusCode.Created, idea.StatusCode);
            var ideaBody = await Body(idea);
            Same("idea title", payload.Trim(), ideaBody, "title");
            Same("idea location", payload.Trim(), ideaBody, "location");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Emoji_right_to_left_and_zero_width_text_round_trips_unchanged()
    {
        var world = await BuildWorld();
        var owner = world.Owner;
        var space = $"/api/spaces/{world.SpaceId}";
        var failures = new List<string>();
        foreach (var sample in UnicodeSamples)
        {
            var post = await CreatedBody(owner, space + "/feed/posts", new { text = sample });
            var comment = await CreatedBody(owner, $"{space}/feed/posts/{post.GetProperty("id").GetGuid()}/comments", new { text = sample });
            var evt = await CreatedBody(owner, space + "/events", new { title = sample, location = sample, startsAt = DateTimeOffset.UtcNow.AddDays(2), timeZone = "UTC" });
            var album = await CreatedBody(owner, space + "/memories/albums", new { title = sample });
            var created = await CreatedBody(owner, "/api/spaces", new { name = sample, type = "Friends" });
            var fetched = await owner.Client.GetFromJsonAsync<JsonElement>($"{space}/feed/posts/{post.GetProperty("id").GetGuid()}");
            foreach (var (what, actual) in new[]
            {
                ("post", post.GetProperty("text").GetString()), ("comment", comment.GetProperty("text").GetString()), ("event", evt.GetProperty("title").GetString()),
                ("event location", evt.GetProperty("location").GetString()), ("album", album.GetProperty("title").GetString()), ("space", created.GetProperty("name").GetString()),
                ("fetched post", fetched.GetProperty("text").GetString()),
            })
            {
                if (actual != sample)
                {
                    failures.Add($"{what} changed '{sample}' into '{actual}'");
                }
            }
        }

        var profile = await world.Member.Client.PutAsJsonAsync("/api/accounts/me", new { displayName = UnicodeSamples[0] });
        Assert.Equal(UnicodeSamples[0], (await Body(profile)).GetProperty("displayName").GetString());
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Lengths_are_counted_in_UTF16_units_consistently_and_never_overflow_the_database()
    {
        var owner = await NewUser();
        Assert.Equal(HttpStatusCode.Created, (await owner.Client.PostAsJsonAsync("/api/spaces", new { name = new string('a', 60), type = "Friends" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PostAsJsonAsync("/api/spaces", new { name = new string('a', 61), type = "Friends" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await owner.Client.PostAsJsonAsync("/api/spaces", new { name = string.Concat(Enumerable.Repeat("\U0001F600", 30)), type = "Friends" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Client.PostAsJsonAsync("/api/spaces", new { name = string.Concat(Enumerable.Repeat("\U0001F600", 31)), type = "Friends" })).StatusCode);

        var spaceId = await CreateSpace(owner);
        var maximal = await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/feed/posts", new { text = string.Concat(Enumerable.Repeat("\U0001F600", 1000)) });
        Assert.Equal(HttpStatusCode.Created, maximal.StatusCode);
        var tooMany = await owner.Client.PostAsJsonAsync($"/api/spaces/{spaceId}/feed/posts", new { text = string.Concat(Enumerable.Repeat("\U0001F600", 1001)) });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }

    [Fact]
    public async Task Whitespace_only_and_NUL_text_is_rejected_or_stored_without_a_server_error()
    {
        var world = await BuildWorld();
        var space = $"/api/spaces/{world.SpaceId}";
        var blank = await world.Owner.Client.PostAsJsonAsync(space + "/feed/posts", new { text = " \t\r\n   " });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

        foreach (var url in new[] { space + "/feed/posts", $"{space}/feed/posts/{world.PostId}/comments", space + "/memories/albums" })
        {
            var response = await SendRaw(world.Owner.Client, HttpMethod.Post, url, "{\"text\":\"a\\u0000b\",\"title\":\"a\\u0000b\"}");
            Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.BadRequest, $"POST {url} with a NUL character answered {(int)response.StatusCode}");
        }

        var register = await SendRaw(NewClient(), HttpMethod.Post, "/api/accounts/register",
            $"{{\"email\":\"{NewEmail()}\",\"password\":\"{StrongPassword}\",\"displayName\":\"a\\u0000b\",\"inviteCode\":\"{BootstrapCode}\"}}");
        Assert.True(register.StatusCode is HttpStatusCode.Created or HttpStatusCode.BadRequest, $"register with a NUL character answered {(int)register.StatusCode}");
    }
}
