# Notifications

In-app notification center (`/api/notifications`) plus email delivery of the important ones. Notifications live in the
`notifications` table (`Shared/Notifications`); other modules write them through `INotifier`, which never fails the
calling request (a write error is logged). The backend never sends display text: clients render a localized sentence
from `type` and `payload`.

## Types and payloads
| Type | Payload | Sent to | Emailed |
|---|---|---|---|
| `event.invited` | `{eventId, title, startsAt, timeZone, spaceName}` | every other member when an event is created | yes |
| `event.updated` | same | Going and Maybe attendees (not the editor) after a material change | yes |
| `event.cancelled` | same | Going and Maybe attendees | yes |
| `event.reminder` | same plus `hoursBefore` (24 or 1) | Going and Maybe attendees | yes |
| `memory.removal_requested` | `{mediaId, spaceName, requestedBy}` | Owner/Admin members and the uploader (not the requester) | yes |
| `expense.added` | `{expenseId, description, amountMinor, currency, spaceName, addedBy}` | participants other than the creator (see `expenses.md`) | no |
| `settlement.recorded` | `{settlementId, amountMinor, currency, spaceName, fromName, toName}` | the other party of the payment | no |
| `poll.created` | `{pollId, question, spaceName, createdBy}` | every other member when a poll is created (see `polls-and-quotes.md`) | no |
| `list.item_assigned` | `{spaceId, spaceName, listId, listTitle, itemText, by}` | the assignee of a list item, when set or changed by someone else (see `lists.md`) | no |
| `feed.comment` | `{postId, commentId, spaceName, commenterName, excerpt}` | the post author, never for their own comment | no (too chatty) |
| `space.member_joined` | `{spaceName, memberName}` | Owner/Admin members, never the joiner, not on a repeated join | yes |

`excerpt` is at most 140 characters. Unknown future types are returned as they are stored. `spaceId` on a row is the
space the notification belongs to (null for none).

## Endpoints (signed in, per-user)
- `GET /api/notifications?cursor=&limit=&unread=` returns `{items, nextCursor}`, newest first (`createdAt`, then id),
  keyset pagination, limit default 20, max 50. `unread=true` filters unread ones. An invalid cursor is a 400
  validation problem. Item: `{id, type, spaceId, spaceName, payload, createdAt, readAt}`; `spaceName` is the current
  name of the space (join), `payload.spaceName` is the name as written.
- `GET /api/notifications/unread-count` returns `{count}`, the real number (the UI caps the badge).
- `POST /api/notifications/{id}/read` returns 204; idempotent, `readAt` is set once.
- `POST /api/notifications/read-all` returns 204 and marks the caller's unread ones.
- `DELETE /api/notifications/{id}` returns 204 (hard delete).

Another user's id, an unknown id or a hidden notification all answer 404 `not_found`.

### Privacy: hidden after leaving a space
Rows with a `spaceId` are only visible while the user is still a member of that space (join on `space_members`), for the
list, the count, read, read-all and delete. A removed member therefore never receives the space name or payload of
old notifications. If they are re-added the notifications reappear. No audit entries are written for reading or
dismissing.

## Retention
A Quartz job (`notification-retention`, daily 03:30 UTC) deletes read notifications older than 90 days and any
notification older than 180 days, measured on `createdAt`.

## Email delivery
Email is an outbox on the `notifications` table: `EmailAttempts`, `EmailLastAttemptAt`, `EmailSentAt`,
`EmailLastError` (max 500 characters). The Quartz job `notification-emails` runs every minute
(`[DisallowConcurrentExecution]`) and calls `NotificationEmailService.SendPendingAsync`, which can also be called
directly with a `TimeProvider` in tests.

A notification is picked up when all of these hold:
- its type is email eligible (table above),
- `EmailSentAt` is null and `EmailAttempts` < 3,
- it was created in the last 24 hours (older ones are never sent),
- the user has `emailNotifications` on (default true) and an email address, and is still a member of the space,
- the backoff has passed: the last attempt was at least `attempts * 5` minutes ago (0 for a first try).

Each notification is claimed with an atomic compare-and-set update (`EmailAttempts` is incremented and
`EmailLastAttemptAt` stamped only if the row still has the attempts value that was read and no `EmailSentAt`), so
parallel runs and multiple instances send an email once. After the send, `EmailSentAt` is stamped, or on failure the
truncated exception text goes to `EmailLastError` and the attempt counter stays incremented. A crash between claim and
send costs one attempt but never produces a duplicate. One failing recipient does not block the others and the job
never throws.

SMTP uses the existing `Email:Smtp` options and MailKit. When SMTP is not configured a logging sender is registered
(like `LoggingAccountEmailSender`): it logs the recipient and subject, and the notification is marked as sent so it is
not retried forever. `Notifications:EmailEnabled=false` turns the job off (default on; tests set it false).

Mails are plain text, localized from the recipient's `Locale` (`nl`, otherwise `en`): subject, a short body with the
event time shown in the event's own time zone, a link (`Accounts:WebBaseUrl` plus the event, events list, memories,
members page, or `/notifications`) and the hint that the mails can be turned off in the profile (`/profile`).

## Preferences and push
Per-category, per-channel preferences, muted spaces, quiet hours and web push are in `push-notifications.md`. In short:
every sender goes through `NotificationPlanner`, which decides per recipient whether the in-app row exists
(`InAppHidden` rows exist only to feed email or push and are invisible in every list, count and read endpoint),
whether an email may be queued (`EmailSuppressed`, `EmailNotBefore` for quiet hours) and whether a push is requested
(`PushRequested`). The email job additionally skips rows with `EmailSuppressed` and rows whose `EmailNotBefore` has not
passed.

## Account setting
`emailNotifications` (bool, default true, also for existing users) is part of `GET/PUT /api/accounts/me`; `PUT` is
partial, an omitted field keeps its value. It stays in sync with the email switches of the preferences (see
`push-notifications.md`). The profile section of the personal data export contains it, and the export
lists the user's notifications (including `EmailSentAt`). Deleting the account deletes its notifications.

## Personal data notes
Email bodies contain event titles, space names and member names only; they are sent to the account email address,
whether or not it is confirmed. Failed-send errors may contain the SMTP server's response text, not the message body.
