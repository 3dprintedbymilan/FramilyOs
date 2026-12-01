# Events

Module key `events` (on by default for Couple, Friends, Family and Festival spaces). URLs live under
`/api/spaces/{id}/events/...` plus `GET /api/events/upcoming`, and follow `spaces-roles.md`: non-member 404
`not_found`, module disabled 404 `module_disabled`, missing role 403 `forbidden`. Deleted events, and events the caller
was excluded from, answer 404 everywhere.

## Permissions
| Action | Creator | Admin / Owner | Other member | Excluded member | Non-member |
|---|---|---|---|---|---|
| Create event | yes | yes | yes | n/a | 404 |
| Read event, list, attendees | yes | yes | yes | 404 | 404 |
| RSVP, change or remove own RSVP | yes | yes | yes | 404 | 404 |
| Edit, delete, close RSVPs, change capacity | yes | yes | 403 | 404 | 404 |
| Remove / restore attendee, list exclusions | yes | yes | 403 | 404 | 404 |

Every member is invited implicitly. Delete is a soft delete (`DeletedAt`); the cover object is removed from storage.
The organizer cannot be removed from their own event (400). Removing an attendee deletes their RSVP and adds an
exclusion row, so the event disappears for them (list, get, upcoming, attendees, RSVP); restoring deletes the exclusion.
Audit actions (with `SpaceId`): `event.created`, `event.updated`, `event.deleted`, `event.rsvp_changed`,
`event.attendee_removed`, `event.attendee_restored`.

## Time zones
`startsAt` and `endsAt` are stored as UTC `timestamptz`; `timeZone` keeps the event's IANA id (for example
`Europe/Brussels`) so clients can show wall-clock time. `EventTimeZones.IsValid` accepts only IANA-shaped ids, resolves
them with `TimeZoneInfo` and, where the platform does not know the id directly (older Windows), falls back to
`TimeZoneInfo.TryConvertIanaIdToWindowsId`. Windows display names such as `Pacific Standard Time` are rejected.
`startsAt` may be at most one day in the past on create (on update only when it changes); `endsAt` must be after it.

## Update semantics
`PUT` is a full replacement of the editable fields: omitted `capacity` clears the limit, omitted `coverImageKey` removes
the cover (and deletes its object), omitted `description` or `location` clear them. Only `rsvpClosed` keeps its current
value when omitted. Lowering capacity below the going count keeps existing RSVPs; the event is then simply full.

## RSVP rules
Statuses `Going`, `Maybe`, `Declined` (case-insensitive on input, one row per event and user). `Going` on a full event
for someone who is not already Going answers 409 `event_full`. When `rsvpClosed` is set, any RSVP change or removal
answers 409 `rsvp_closed`. Capacity is race safe: the RSVP runs in a transaction that first locks the event row
(`SELECT ... FOR UPDATE`), then counts Going and writes, so parallel requests are serialized.

## Listing
Keyset pagination on `(startsAt, id)`; `limit` default 20, max 50; `nextCursor` null on the last page.
* Default: upcoming, `coalesce(endsAt, startsAt) >= now`, ascending.
* `from` and `to` together: every event overlapping the range (`startsAt < to` and `coalesce(endsAt, startsAt) >= from`),
  range at most 62 days, at most 500 items, no paging.
* `order=desc` (with optional `to`, default now): past events (`coalesce(endsAt, startsAt) < to`), newest first, paged.
* `GET /api/events/upcoming?limit=` (default 10, max 30): next events across the caller's spaces where `events` is enabled.

## Reminders
Quartz job `event-reminders` runs every minute (`[DisallowConcurrentExecution]`, in-memory store) and calls
`EventReminderService.SendDueRemindersAsync`, which reads the clock from `TimeProvider`. For non-deleted events not yet
started:
* Start within 24h, `reminder24hSentAt` null and the event created at least 24h before the start: 24h reminder.
  Events created less than 24h ahead skip it.
* Start within 1h and `reminder1hSentAt` null: 1h reminder; it also stamps the 24h column so a late run never sends both.

Recipients are members whose RSVP is Going or Maybe. The sent column is claimed with a conditional `UPDATE ... WHERE
column IS NULL` in the same transaction as the notification inserts, so restarts and multiple instances never double-send.
Changing `startsAt` resets both columns. `Events:RemindersEnabled=false` turns the job into a no-op (the tests use it).

## Notifications
Shared table `notifications` (`Shared/Notifications`, `INotifier`). Failures to write notifications are logged and never
fail the request. Types, with payload `{eventId, title, startsAt, timeZone, spaceName, hoursBefore?}`:
| Type | Sent when | Recipients |
|---|---|---|
| `event.invited` | event created | every other member |
| `event.updated` | start time or location changed | Going / Maybe, except the editor |
| `event.cancelled` | event deleted | Going / Maybe, except the actor |
| `event.reminder` | 24h / 1h before (`hoursBefore`) | Going / Maybe |

## Personal data
The export lists the user's events and RSVPs (module `Events`) and their notifications (module `Notifications`).
Removing a member from a space or leaving it deletes their RSVPs and exclusions in that space. Account deletion removes the user's RSVPs, exclusions, notifications and the events they created (with cover objects).
