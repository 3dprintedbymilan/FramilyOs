# Calendar sync (Google, Outlook, iCloud and calendar links)

Per-user, opt-in two-way sync between Framily and a dedicated calendar named "Framily" in the user's Google or Microsoft 365 / Outlook.com account. It is off unless the provider credentials are configured. An unconfigured provider is listed with `available: false`, hidden by the web app, and `POST /api/calendar/connections/{provider}/start` answers 404 `provider_unavailable`.

Code: `api/src/Framily.Api/Modules/Calendar/Sync`.

## How it works

- `ICalendarProvider` has a Google and a Microsoft implementation on plain `HttpClient` (no SDKs). Tests replace `ICalendarProviders` with an in-memory fake.
- Connect: `POST /connections/{provider}/start` stores a random single-use `state` (only its SHA-256 is kept) with the user id, the provider, a PKCE verifier (encrypted) and a 10 minute expiry. The callback is anonymous at routing level because the browser comes back from the provider, but it only works for the signed-in user that started the flow: unknown, replayed, expired, wrong-user, wrong-provider and provider-error callbacks all redirect to `/profile?calendar=error` without detail. Success redirects to `/profile?calendar=connected`. The state is claimed with an atomic update, so two parallel callbacks cannot both succeed. A state is a random database value instead of a signed blob because single use needs server state anyway.
- Reconnecting the same account reuses the connection and calendar (also how `needs_reauth` is repaired); a different account wipes the mapping and creates a new calendar.
- A Quartz job runs every 5 minutes (`CalendarSync:Enabled`, off in tests). Sync now and a connect trigger the job immediately. Each connection is synced alone with its own error handling.
- One connection per user and provider.

## Sync rules ("Events out, edits back")

Out (Framily to external):
- Events where the user's RSVP is Going or Maybe (Maybe is pushed as tentative) in spaces where the Events module is on, from 30 days back to 365 days ahead. The description links back to the Framily event.
- If "Birthdays and dates" is on: shared birthdays (once per person, even across spaces) and important dates, as free all-day items, recurring yearly when the date repeats. Birthdays start on the original date so the item never changes. A 29 February item recurs on 29 February in Outlook, so it is skipped in non-leap years there; Google uses the last day of February.
- Create, update and delete follow Framily: RSVP changed to Declined or removed, event deleted, space left, setting switched off. A hash of the pushed fields (`lastPushedHash`) makes a sync without changes a no-op.

Back (external to Framily), using Google `syncToken` and the Microsoft delta link, for items we pushed only. Our own echoes are skipped by comparing the stored etag / change key.
- Title, time or location changed on an event copy:
  - the user is the event creator, or Admin/Owner of the space: the change is applied to the Framily event (audit `calendar.sync.updated`, normal `event.updated` notification to the other Going/Maybe attendees when time or location changed);
  - anyone else: the external copy is reverted to the Framily version on the push that follows in the same run.
- Conflict (Framily edited since the last push and the external copy edited too): Framily wins, unless the external change is newer than `lastPushedAt` and was made by the event creator.
- A change that would not be valid in Framily (empty or too long title, end before start, an all-day event turned into a timed one) is reverted instead of applied.
- Description edits are ignored.
- External copy deleted: Framily never deletes the event from outside (too destructive). The user's RSVP is set to Declined (audit `calendar.sync.declined`) and the event stays for everybody else. This applies to every user, not only the creator, because deleting your own copy is the natural way to say you are not coming.
- Birthdays and important dates are one way: edits are reverted and a deleted copy is created again.
- A user leaving a space, or being removed, loses that space's items in the external calendar on the next sync.

## Errors

- 401, `invalid_grant` or an unreadable stored token: status `needs_reauth`, sync stops, one in-app notification `calendar.reauth_needed` with `{ provider }`. The web app asks the user to reconnect.
- 429 and 5xx: exponential backoff per connection (2, 4, 8 minutes, at most 6 hours, `Retry-After` respected). After 5 failures in a row the status is `error`; it returns to `active` after the next success. Other users are never affected.
- A single item the provider rejects with another 4xx is skipped and logged without its content.

## Busy times

`GET /api/me/calendar/busy?from&to` accepts `YYYY-MM-DD` or ISO 8601 instants (at most 62 days) and returns `{ items: [{ start, end }] }` without titles, from connections with `showBusy` on. Only the primary or default calendar of the account is read, never the dedicated Framily calendar, so synced Framily events do not make the hint fire on themselves. Google needs the extra `calendar.freebusy` scope: turn `showBusy` on by connecting with `POST /start?showBusy=true`; `PUT` with `showBusy: true` on a connection without that permission answers 409 `busy_scope_missing`. Microsoft needs no extra scope.

## Privacy and security

Scopes (least privilege that still works):
- Google: `calendar.app.created` (only calendars this app created, so Framily cannot read the user's other calendars), `calendar.freebusy` only when busy times are enabled, plus `openid email` (non-sensitive) to show the account address.
- Microsoft: `offline_access User.Read Calendars.ReadWrite`. Microsoft has no narrower calendar scope; Framily only touches the calendar it created, plus read of the default calendar view when busy times are on.

Stored: provider, account email, the external calendar id, status, flags, the sync token, a per event mapping (external id, etag, hash, timestamps). Titles of external events are not stored. Access and refresh tokens are encrypted with ASP.NET Data Protection, whose key ring is persisted in the database (`PersistKeysToDbContext`, table `DataProtectionKeys`) so tokens survive deploys and scaling. Tokens, codes and secrets are never returned by the API, never logged (errors carry only the HTTP status and the provider error code) and never part of the data export, which lists connections without tokens. Disconnecting revokes the token at the provider (Google; Microsoft has no revoke endpoint, the user can remove the app at https://account.live.com/consent/Manage or in My Apps), deletes the Framily calendar with everything in it (events a user added to that calendar are lost too) and removes tokens and mapping. Deleting the account does the same.

Introducing Data Protection keys in the database signs everyone out once on the first deploy, because the cookie keys change.

## Setup

Redirect URIs, for both providers (use your real web origin, the same as `Accounts__WebBaseUrl`):
- `https://<web-origin>/api/calendar/connections/google/callback`
- `https://<web-origin>/api/calendar/connections/microsoft/callback`

### Google Cloud

1. Create a project at https://console.cloud.google.com and enable the Google Calendar API.
2. Google Auth Platform > Branding and Audience: user type External, app name, support email, authorised domain.
3. Data Access: add `.../auth/calendar.app.created` and `.../auth/calendar.freebusy` (plus `openid` and `email`). These are sensitive scopes: Google requires verification before the app is published. While the app is in Testing, only listed test users can connect and refresh tokens expire after 7 days (they then get `needs_reauth`). Add yourself and family as test users, or publish and complete verification.
4. Clients > Create client > Web application. Add the Google redirect URI above. Copy the client id and secret.

### Microsoft Entra

1. https://entra.microsoft.com > App registrations > New registration. Supported account types: "Accounts in any organizational directory and personal Microsoft accounts" (tenant `common`, the default). Pick a single tenant only for a closed group and set `CalendarSync__Microsoft__Tenant` to its tenant id.
2. Platform: Web, redirect URI the Microsoft one above.
3. API permissions: Microsoft Graph, delegated: `User.Read`, `Calendars.ReadWrite`, `offline_access`. No admin consent is needed for personal accounts; some organisations require admin consent for users.
4. Certificates and secrets: New client secret. Copy the value (not the id). Secrets expire (at most 24 months): put the expiry in a calendar, an expired secret makes every refresh fail and every connection `needs_reauth`.

### Secrets wiring

GitHub environment `production`:

| Name | Kind | Bicep parameter | Container app env |
| --- | --- | --- | --- |
| `GOOGLE_CALENDAR_CLIENT_ID` | variable | `googleCalendarClientId` | `CalendarSync__Google__ClientId` |
| `GOOGLE_CALENDAR_CLIENT_SECRET` | secret | `googleCalendarClientSecret` (secure) | `CalendarSync__Google__ClientSecret` via container app secret `google-calendar-secret` |
| `MICROSOFT_CALENDAR_CLIENT_ID` | variable | `microsoftCalendarClientId` | `CalendarSync__Microsoft__ClientId` |
| `MICROSOFT_CALENDAR_CLIENT_SECRET` | secret | `microsoftCalendarClientSecret` (secure) | `CalendarSync__Microsoft__ClientSecret` via `microsoft-calendar-secret` |

`deploy-production.yml` passes them to `infra/main.bicep`. All four are empty by default, and a provider is only configured when both its id and secret are set. Locally, use user secrets or environment variables with the same `CalendarSync__...` names.

Other settings: `CalendarSync:Enabled` (default true), `CalendarSync:SyncNowPerMinute` (default 1, per connection), `CalendarSync:CallbackRequestsPerMinute` (default 30 per IP), `CalendarSync:Microsoft:Tenant` (default `common`).

## Existing calendars, iCloud and calendar links

Added on top of the sync above (issue 193). Why it is built this way is noted per item.

### Choosing where Framily events go

- `GET /api/calendar/connections/{id}/calendars` returns `{ items: [{ id, name, primary, writable, color, dedicated }] }`. Our own dedicated "Framily" calendar is left out on purpose: the web app shows it as a fixed, recommended option.
- `PUT /api/calendar/connections/{id}` accepts `targetCalendarId`. An explicit `null` or empty string means the dedicated calendar, an absent property changes nothing (the request class tracks presence, because a plain nullable cannot tell the two apart). Any other value must be a writable calendar of the account. The connection view returns `targetCalendarId: null` while the dedicated calendar is the target.
- Every sync map row stores the calendar its copy lives in (`calendarId`). Changing the target deletes our copies (only mapped ids, never anything else) in the old calendar and creates them in the new one on the next queued sync; the delta token is reset. Repeating the sync is a no-op.
- Disconnecting deletes the dedicated calendar and our mapped copies in any other calendar. The user's own events are never edited or deleted; the two-way rules above only apply to ids in the map.
- The dedicated calendar is created at connect time for Google, Microsoft and iCloud and kept when another target is chosen, so switching back is instant.

### Showing the user's own events in Framily (private)

- `importEvents` and `importCalendarIds` (at most 50, all must exist in the account) on `PUT`. Nothing is imported until the user picks calendars. Deselecting a calendar or turning import off deletes its stored rows immediately.
- Import is a full refresh of the window 30 days back to 365 days ahead, every 15 minutes (30 for links), forced after a settings change or sync now. A windowed refresh was chosen over delta tokens because recurring events are expanded by the provider (Google `singleEvents`, Microsoft `calendarView`) or by our parser, and an expanded instance has no stable change feed.
- Rows live in `external_events` (connection, calendar id and name, external id, user, title, location, start and end in UTC, all-day flag, updated at). Title and location are cut to 200 characters and stripped of control characters. They cascade with the connection and the account, and are part of the personal export of that user.
- `GET /api/me/calendar` adds items with `type: "external"` for the caller only: `{ id, connectionId, calendarName, title, start, end, allDay, location }`. All-day items use `YYYY-MM-DD` with an exclusive end. `?external=false` hides them (default true). The space calendar never includes them.
- Items we pushed are not imported again: skipped when the event id (or the series master id of an expanded instance) is in the map, and any UID ending in `@framily` is skipped, which also covers subscribing to your own Framily feed.
- Busy hint: imported timed events of connections with `showBusy` are included (all-day items are not busy). The provider free/busy query is only used while the target is the dedicated calendar; with an existing calendar as target it would report our own events, so busy then comes from the imported events only.

### Privacy table

| Data | Shown to | Never shown in |
| --- | --- | --- |
| Imported events (titles, times, location) | the owner, in `/api/me/calendar` and the personal export | other members, space calendars, the published ICS feed, notifications, reminders, exports of others |
| Events Framily pushed to the target | the owner's external calendar | n/a |
| Credentials (OAuth tokens, app password, link URL) | nobody; encrypted with Data Protection | responses, logs, exports |

### Scopes

- Google: `openid email calendar.events calendar.readonly calendar.app.created`. `calendar.events` writes into an existing calendar and `calendar.readonly` lists calendars and reads their events (it also covers free/busy, so the separate `calendar.freebusy` scope is gone). `calendar.app.created` is kept because creating and deleting the dedicated calendar needs it and `calendar.events` does not allow that. All are sensitive scopes: update the OAuth consent screen (Data Access) and, while the app is in Testing, keep the test users listed; for publishing, resubmit for verification with the new scopes and the justification "show the user's own events and let them choose the calendar Framily writes to".
- Existing Google connections made with `calendar.app.created` only are set to `needs_reauth` by the migration with the reason "Framily now needs permission to see your existing calendars. Reconnect to continue syncing." The existing reauth banner handles it; reconnecting the same account keeps the target and mapping.
- Microsoft: unchanged (`Calendars.ReadWrite` already allows reading all calendars).

### Apple iCloud (CalDAV)

Apple has no OAuth for calendars, so the user creates an app-specific password:
1. Sign in at https://appleid.apple.com, Sign-In and Security, App-Specific Passwords.
2. Generate one named "Framily" (format `xxxx-xxxx-xxxx-xxxx`; two-factor authentication must be on).
3. Enter the Apple ID and that password in Framily: `POST /api/calendar/connections/icloud { appleId, appPassword }`. It is validated by CalDAV discovery against `https://caldav.icloud.com`, stored encrypted (never returned or logged) and answers 201 with the connection. Wrong details answer 400 `invalid_credentials`; an outage 502 `provider_unreachable`. Posting again for the same Apple ID replaces the password and repairs `needs_reauth`.

Implementation notes: plain `HttpClient`, `PROPFIND` discovery (principal, calendar home, calendars with VEVENT support and privileges), `MKCALENDAR` for the dedicated calendar, `PUT` and `DELETE` of `{uid}.ics` with our own UIDs, `REPORT calendar-query` for edits (guarded by the calendar `getctag`, so an unchanged calendar costs one request) and for the import window. Only `*.icloud.com` https hosts are contacted, including after redirects, so the password cannot be sent elsewhere. Recurrence handling is in `IcsParser` (DAILY, WEEKLY with BYDAY, MONTHLY and YEARLY with BYMONTHDAY or ordinal BYDAY, INTERVAL, COUNT, UNTIL, EXDATE, RECURRENCE-ID overrides, CANCELLED, TZID with daylight saving). Rules outside that set show the event once instead of dropping it.

### Calendar links (ICS, read-only)

`POST /api/calendar/connections/ics { url, name }` (webcal and webcals are converted to https; at most 10 per user; 409 `duplicate` for the same link; 400 `invalid_url` otherwise). The link is encrypted at rest because many calendar links contain a secret token.

SSRF protections (`PublicNetworkGuard`, `IcsLinkFetcher`), all covered by tests:
- https only, port 443 only, no user info, no `localhost`.
- The check is made on the connection, not only on the URL: a `ConnectCallback` resolves the host and refuses the request when any answer is loopback, private, link-local (including the cloud metadata address), carrier-grade NAT, multicast, reserved or documentation space, unique-local IPv6, or an IPv4-mapped, NAT64 or 6to4 form of those. It then connects to the checked address, so DNS rebinding between check and use is not possible.
- Redirects are followed by hand, at most 3, and every hop goes through the same URL check and connect check. Proxies are disabled because they would hide the target address.
- 10 second overall timeout, 5 MB maximum body (counted while streaming, not trusted from headers), the body must start with `BEGIN:VCALENDAR`.
- Errors never contain the URL.

Imported links appear as read-only personal items; the connection view has `writable: false` and `PUT` with a target answers 400 `calendar_not_writable`.

### Operational notes

- Rate limit `calendar-link` (default 10 per minute per user, `CalendarSync:LinkRequestsPerMinute`) on the iCloud and link endpoints, since each call makes an outbound request.
- The migration backfills `DedicatedCalendarId` and the map `CalendarId` from the existing calendar, and allows several `ics` connections per user (the unique index on user and provider excludes `ics`).
- `providers[]` in the connections list now includes `icloud` and `ics` (always available) with an `auth` of `oauth`, `password` or `link`.
