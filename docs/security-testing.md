# Security testing

The MVP release gate requires that non-members cannot reach private content, that revoked or expired invitations cannot be reused, that removed members lose access immediately, and that every write endpoint validates its input. This is enforced by automated tests under `api/tests/Framily.Api.Tests`; they run with `dotnet test -c Release` from `api/` and use Testcontainers PostgreSQL like the rest of the suite.

## What the suites guarantee

| Suite | Guarantees |
| --- | --- |
| `RouteSecurityTests` | Every mapped endpoint has a rule in the registry. Without a session every endpoint outside the anonymous allow-list answers 401. A signed-in non-member gets 404 (never 403, 200 or data) on every space route, and the answer is identical to the answer for a space that does not exist. Ids of space A never resolve under space B, even for someone who is in both. Insufficient role gives 403. A disabled module gives 404 `module_disabled` for feed, events, memories and expenses routes. A removed member gets 404 on every space route with the same session. Own-resource routes (account invites, notifications) answer 404 for other users' ids. |
| `PrivateContentAccessTests` | Reviewer-style scenarios: posts, comments, event URLs, media and albums, upload URLs and aggregate feeds (`/api/spaces`, `/api/feed/updates`, `/api/events/upcoming`, `/api/notifications`, export) never contain content of spaces the caller is not in. Member lists and the public invite preview expose no e-mail addresses. |
| `UploadKeyOwnershipTests` | An upload key issued for space A cannot be registered in space B, one user cannot register another user's key, hand-crafted keys (traversal, wrong shape, other prefixes) are rejected, a key can be claimed once, never-uploaded objects are rejected, albums and covers cannot cross spaces, avatar keys must be the caller's own uploaded object. |
| `MemberRemovalTests` | Removal and leaving take effect on the next request without signing in again, for feed, events, memories, uploads and notifications. A removed member's notifications for that space disappear (list, unread count, read, delete) while other spaces stay. Demotion is immediate. A deleted account's cookie and sessions from before a password reset stop working. |
| `InviteSecurityTests` | Platform invites and space invites: revoked, expired, used-up and wrong or malformed codes are rejected on register, preview and join with the same answer. A failed registration does not burn an invite. Only admins manage invites and invite ids do not work across spaces. Removed-member rejoin policy (below). `InviteRateLimitTests` checks the rate limit on code guessing. |
| `InputValidationTests` | Every write endpoint survives mutated fields (wrong types, NUL characters, huge or negative numbers, far-past and far-future dates, oversize strings, invalid GUIDs) without a 500, and every 4xx is `application/problem+json`. Malformed bodies give 400 on every body route. Cursors, limits, dates and filters are fuzzed. Hostile text (SQL, HTML) is stored and returned unchanged as `application/json` with `X-Content-Type-Options: nosniff`. Emoji, right-to-left and zero-width text round-trips. Lengths are counted in UTF-16 units. |

## Route registry

`RouteRegistry.cs` lists one `RouteRule` per HTTP method and route pattern. `RouteSecurityTests` reads all endpoints from the application's `EndpointDataSource` and compares them with the registry:

- an endpoint without a rule fails the test and names the missing rule,
- a rule without an endpoint (stale) fails the test,
- an endpoint registered as anonymous must carry a written reason, must not require authorization and, when marked `RateLimited`, must carry the rate limit policy,
- every other endpoint must carry `RequireAuthorization()` and must answer 401 without a cookie.

Patterns are written without route constraints and without a trailing slash (`/api/spaces/{id}/feed/posts/{postId}`).

Access kinds:

| Access | Meaning | Checked as |
| --- | --- | --- |
| `Anonymous` | Works without a session (allow-list, needs a reason) | documented, rate limited where flagged |
| `SignedIn` | Needs a session, acts on the caller's own data | 401 without a cookie |
| `OwnResource` | Needs a session and an id that belongs to the caller | 404 for other users' ids |
| `Space` | Under `/api/spaces/{id}`, needs membership | 404 non-member, 404 removed, 403 below `MinRole`, 404 `module_disabled` when `Module` is set |

Anonymous allow-list and why: `/health`, `/health/ready` (platform probes, no data), `/api/modules` (static module names), `/openapi/{documentName}.json` (Development only), `register`, `login`, `email/confirm`, `email/resend`, `password/forgot`, `password/reset` (account entry points, rate limited, no account enumeration), `GET /api/spaces/invites/{code}` (invite preview before sign-in; the code is the capability and only space name, type, member count and inviter name are returned, rate limited).

## How to add an endpoint

1. Map the endpoint. Use `RequireAuthorization()` unless it must be anonymous. Space routes go under `/api/spaces/{id:guid}` with `RequireSpaceRole(...)` or `RequireSpaceModule(...)`.
2. Run the suite. `RouteSecurityTests.Every_endpoint_that_exists_has_a_security_rule...` fails and prints the missing `METHOD pattern`.
3. Add a rule in `RouteRegistry.Build()`:
   - `InSpace("POST", "/feed/things", module: "feed", body: () => new { text = "x" })`, with `role:` for admin or owner routes and a body factory that is valid in shape,
   - `SignedIn(...)` for per-user routes, `Own(...)` for routes with an id of the caller's own resource,
   - `Anonymous(...)` only with a reason; add `rateLimited: true` for anything that accepts credentials or codes.
4. If the route has a path parameter with a new name, add it to `RouteRule.ResourceParameters` and to `SpaceWorld.Ids()` so it resolves to a real resource.
5. If the route writes data, add it to the sweep list in `InputValidationTests.Every_write_endpoint_survives_mutated_fields...` with a valid baseline body.
6. If the endpoint creates private content, extend `BuildWorld` in `SecurityTestBase` so the route sweeps run against real data.

## Decisions and known gaps

- **Removed members and old invites.** Removal by an admin blocks the removed person from joining again with any invitation created before the removal; a new invitation issued after the removal works. Leaving voluntarily does not block rejoining. The rule uses the `space.member_removed` audit entry, so audit retention must keep those entries for as long as invites can live (maximum 30 days).
- **Presigned download URLs (accepted risk).** They are valid for 15 minutes by default (`Storage:DownloadUrlMinutes`, clamped to 1..60, used by feed, events and memories). A removed member who copied a URL can still download that object until it expires; the API never issues new URLs after removal. Shorter lifetimes were rejected on purpose: a page that stays open (a feed, an album, an event) would show broken images after a few minutes, and the exposure is limited to objects the person could already see, for a few minutes, via a URL they must have saved. Operators who need a tighter bound can lower the value.
- **Event attendance of removed members** is cleared: removing a member (by an admin) or leaving deletes their RSVPs and event exclusions in that space in the same transaction, so counts, attendee lists and reminders no longer include them. Rows left behind by removals made before this change are not cleaned up.
- **`POST /api/spaces/{id}/media/upload-url`** is intentionally not module-gated: it is available to every member whatever modules are enabled, because feed, events and memories share it and it only issues a short-lived URL for a key that must still be claimed through a module endpoint (which is module-gated) before it is usable.
- **Request size.** The API rejects request bodies larger than 1 MB (`Api:MaxRequestBodyBytes`, default 1048576) with 413 `application/problem+json`, both by `Content-Length` up front and through the Kestrel request body limit for chunked bodies. Uploads go directly to storage through presigned URLs, so no API endpoint needs more.
- **Not covered:** cross-site request forgery (SameSite=Lax cookie only), storage-provider access policy of the bucket itself, and e-mail content.
