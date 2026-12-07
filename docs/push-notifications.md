# Push notifications and notification preferences

Per-user control over what Framily tells you and where (in the app, by email, as a push on your phone or computer).
Preferences are in `Shared/Notifications/NotificationPreferences.cs`, web push in `Modules/Notifications/WebPush.cs`,
`PushDelivery.cs` and `NotificationPreferenceEndpoints.cs`. The in-app list and email outbox are described in
`notifications.md`.

## Categories
Every notification type belongs to one category (`NotificationCategories.For`); unknown future types fall into `social`.

| Category | Types |
|---|---|
| `events` | `event.invited`, `event.updated`, `event.cancelled`, `event.reminder` |
| `social` | `feed.comment`, `space.member_joined`, unknown types |
| `money` | `expense.added`, `settlement.recorded` |
| `polls` | `poll.created` |
| `lists` | `list.item_assigned` |
| `memories` | `memory.removal_requested` |
| `dates` | `birthday.upcoming`, `date.upcoming` |
| `system` | `calendar.reauth_needed` and anything account or security related |

## Preferences API (signed in)
- `GET /api/me/notification-preferences` returns
  `{ categories: { events: {inApp,email,push}, social, money, polls, lists, memories, dates, system }, mutedSpaceIds: [guid], quietHours: {enabled,start,end,timeZone}, pushAvailable }`.
- `PUT /api/me/notification-preferences` takes the same shape without `pushAvailable` and answers with the new state.
  It is a partial update: an omitted category, channel, `mutedSpaceIds` or `quietHours` keeps its value, a category
  only needs the channels that change. Validation (400 problem details): unknown category, `system.inApp = false`,
  muting a space the user is not a member of (or more than 200), `start`/`end` not `HH:mm`, unknown IANA time zone,
  `start == end` while enabled.
- `GET` only lists muted spaces the user is still a member of, so leaving a space cleans the list.

### Defaults
Without a saved row the defaults are computed: `inApp` on everywhere, `email` equal to the account's old
`emailNotifications` flag for `events`, `social`, `memories` and `dates` (off for `money`, `polls`, `system`), `push` off
until the user has a registered device and then on. Nothing is migrated: users who never save preferences keep following
the old flag. Once a row exists the stored values win, with two keeps-in-sync rules:
- `PUT /api/accounts/me` with `emailNotifications` sets the email switch of `events`, `social`, `memories` and `dates`
  in a saved row, and saving preferences sets `emailNotifications` to "any of those four is on". The profile field keeps
  working and stays in the profile response.
- Registering the first device turns `push` on for every category in a saved row (the user had no device, so the
  stored `push=false` was not a choice). A second device never changes anything.

The `email` switch only matters for types that have an email (`NotificationTypes.EmailEligible`); turning it on for
`money` or `polls` does not send mail.

### Muting and quiet hours
- A muted space produces no notification at all (no row, no email, no push) except `system` ones.
- Quiet hours `{enabled,start,end,timeZone}` may cross midnight (22:00 to 07:00). They never stop the in-app row.
  Push during quiet hours is dropped, not delivered later (a push that arrives hours late is noise). Email is deferred:
  the row stores `EmailNotBefore`, the email job skips it until then (the 24 hour email age limit counts from that
  moment).

## Where the decision is made
`NotificationPlanner.BuildAsync` is the single place that turns "these users get this type" into rows. `Notifier` and
the two reminder services (`EventReminderService`, `CalendarReminderService`, which write rows directly for their own
dedupe) all call it. Per recipient it loads the saved preferences, the legacy email flag and whether the user has a push
device, runs the pure `NotificationPolicy.Decide` and then:
- no channel wanted: no row is stored,
- `InAppHidden`: the row exists only to feed email or push; every in-app query (`Visible`) skips it and the retention job
  deletes such rows after 2 days,
- `EmailSuppressed`: the email job never picks it up, `EmailNotBefore` defers it,
- `PushRequested`: the push job delivers it.

The decision is made when the notification is created, so a later change of preferences does not affect rows that are
already queued. The email job still checks the old `emailNotifications` flag in SQL as a cheap filter, which is why
saving preferences keeps that flag in sync.

## Web push
No third-party service: the API signs and encrypts the messages itself and POSTs them to the push service address
that the browser registered (FCM, Mozilla autopush, Apple), using `HttpClient` only. Encryption is RFC 8291
(`aes128gcm`) and the sender is identified with VAPID (RFC 8292, ES256 token, 12 hour lifetime) using only
`System.Security.Cryptography`; no extra package. A test decrypts the output the way a browser would.

### Configuration
| Setting | Meaning |
|---|---|
| `Push:Vapid:PublicKey` | uncompressed P-256 public key, base64url (65 bytes) |
| `Push:Vapid:PrivateKey` | the 32 byte private scalar, base64url |
| `Push:Vapid:Subject` | `mailto:` address or `https://` URL push services can contact |
| `Push:Enabled` | `false` turns the delivery job off (default on; tests set it false) |
| `Push:TestsPerMinute` | rate limit of the test push per user (default 3) |

When any of the three keys is missing or the pair does not match, push is inert: `pushAvailable` is `false`,
`GET /api/push/public-key` answers 404 `push_unavailable`, registering a device answers 409 `push_unavailable`, and
no notification requests a push. Nothing else changes.

### Generating the keys
No .NET needed: `npx web-push generate-vapid-keys` prints a public and a private key (both base64url). Keep the
private key secret and never change the pair casually: browsers tie a subscription to the public key, so a new pair
silently invalidates every registered device (they answer 401/403 and are dropped after repeated failures).

### Deployment
GitHub environment `production`:

| Name | Kind | Bicep parameter | Container app env |
|---|---|---|---|
| `PUSH_VAPID_PUBLIC_KEY` | variable | `pushVapidPublicKey` | `Push__Vapid__PublicKey` |
| `PUSH_VAPID_PRIVATE_KEY` | secret | `pushVapidPrivateKey` (secure) | `Push__Vapid__PrivateKey` via the `push-vapid-private-key` container app secret |
| `PUSH_VAPID_SUBJECT` | variable | `pushVapidSubject` | `Push__Vapid__Subject` |

All three parameters default to empty; the env entries are only added when all three are set. Local development: put
the keys in user secrets or environment variables with the names above.

### Endpoints (signed in)
- `GET /api/push/public-key` returns `{ publicKey }` (the key the browser passes as `applicationServerKey`).
- `POST /api/me/push-subscriptions` with `{ endpoint, keys: { p256dh, auth }, label? }` answers 201 with
  `{ id, label, createdAt, lastSuccessAt }`. It is an upsert by endpoint: the same endpoint again updates keys and label
  (and resets the failure count); an endpoint that belonged to another user moves to the caller (same browser, new
  login). Maximum 10 devices per user (400 `push_limit`). Label at most 80 characters. The endpoint must be https on
  port 443 without credentials and may not be `localhost` or a private, loopback, link-local or reserved address
  (`PublicNetworkGuard` from the calendar module, so the same rule that protects ICS imports); keys must be a valid
  P-256 point and a 16 byte auth secret.
- `GET /api/me/push-subscriptions` returns `[{ id, label, createdAt, lastSuccessAt }]`. Neither keys nor endpoint are
  ever returned.
- `DELETE /api/me/push-subscriptions/{id}` answers 204, 404 for someone else's id.
- `POST /api/me/push-subscriptions/{id}/test` sends a test push (limit 3 per minute per device, 429 beyond; the limiter runs before authentication so it is keyed by the device id). 200
  `{ delivered: true }`; 409 `push_subscription_gone` when the push service says the device is gone (it is removed);
  502 `push_failed` otherwise.

### Storage
Table `push_subscriptions`: `Id`, `UserId`, `Endpoint` (unique), `P256dhProtected`, `AuthProtected` (ASP.NET Data
Protection, purpose `Framily.Push.Keys.v1`, same key ring as calendar tokens), `Label`, `CreatedAt`, `LastSuccessAt`,
`FailureCount`. Table `notification_preferences`: `UserId`, `SettingsJson` (jsonb), `UpdatedAt`. The notification row
gets `PushRequested`, `PushAttempts`, `PushLastAttemptAt`, `PushSentAt` and the email/in-app flags above.

### Delivery
Quartz job `push-delivery` every 15 seconds (`[DisallowConcurrentExecution]`) calls
`PushDeliveryService.SendPendingAsync`:
- picks rows with `PushRequested`, not yet sent, fewer than 3 attempts, created in the last hour (an older push is
  stale) and, if they belong to a space, only while the user is still a member,
- claims a row with a compare-and-set on `PushAttempts` (like the email outbox) so several instances send once,
- sends the payload to every device of the user. Outcomes per device: delivered (`LastSuccessAt`, failures reset),
  404/410 or invalid stored data (device deleted), 429 or 5xx or a network error (retry), other 4xx such as 401/403
  (counts as a failure, not retried). A device is deleted after 10 consecutive failures,
- retries use a backoff of `attempts * 30` seconds and stop after 3 attempts; a row is finished once any device got it,
  nothing is left to retry, or the attempts are used up. One failing device or user never affects others or a request.

Payload (JSON, at most 2 KB, otherwise the body is shortened): `{ title, body, url, tag, type }`. `title` and `body`
come from the same localised text builder as the emails (`NotificationEmailTemplates.BuildText`, locale of the user,
`nl` or `en`) so a push shows nothing the in-app notification does not (event title, space name, member name, comment
excerpt). `url` is a same-origin path (`/spaces/{id}/events/{eventId}`), `tag` is the notification id, `type` the
notification type. The service worker must only open same-origin urls.

### Privacy and limits
- Push services (Google, Mozilla, Apple) see that a message was sent to a device and its size, not its content
  (encrypted end to end with keys only the browser has). They do learn the device endpoint, which is why it is stored
  only for the user's own delivery and never shown again.
- The personal data export lists the preferences and the devices (id, label, dates) without endpoint or keys;
  deleting the account deletes both.
- Browsers that have no push (or iOS Safari outside an installed app) never register, so they are unaffected. On iOS
  push only works for a web app added to the home screen, iOS and iPadOS 16.4 or later; the user must allow the
  permission from a tap in the app.
- Quiet hours drop pushes instead of delaying them; mutes and categories are evaluated when the notification is
  created.
