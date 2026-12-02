# Calendar, important dates and ICS feed

Module `Calendar` (`api/src/Framily.Api/Modules/Calendar`), space module key `calendar` (on by default for every space
type). Space routes follow `spaces-roles.md`: non-member 404 `not_found`, module off 404 `module_disabled`.

## Important dates
`/api/spaces/{id}/important-dates` (POST 201, GET `{items}`, PUT full replace, DELETE 204 soft delete). Title 1..80,
`date` YYYY-MM-DD (1900-01-01 to 50 years ahead), `kind` Anniversary|Milestone|Custom, `repeatsYearly` default true,
`remindDaysBefore` 0|1|7 default 1, notes at most 300. Creator or Admin/Owner can edit and delete. At most 200 per space
(409 `limit_reached`). The list is ordered by next occurrence, finished one-off dates last. Audit: `date.created`,
`date.updated`, `date.deleted`. Deleting the creator's account keeps the date and sets the author to a former member;
removing a member keeps their dates (no removal hook needed). 29 February occurs on 28 February in non-leap years.

## Birthdays and privacy
Birthdays come from `FramilyUser.Birthday`. `shareBirthday` (default true, existing users migrated to true) is set via
`PUT /api/accounts/me` and returned by `GET /api/accounts/me`. When false the birthday is absent for everyone else and
for the owner's own calendar, ICS feed and reminders. The birth year is never exposed: calendar items carry the
occurrence date and `turning`; the ICS feed anchors the birthday on the current year and omits the age.

## Unified calendar
`GET /api/spaces/{id}/calendar` and `GET /api/me/calendar` with `from`/`to` (YYYY-MM-DD, at most 93 days apart, else
400 on `to`; defaults today and today+30). Events reuse `EventsModule.VisibleEvents` (soft-deleted and excluded events
hidden, declined events stay with `myRsvp: "Declined"`). Events appear only where the events module is on, birthdays and
dates where the calendar module is on.

## Reminders
Quartz job `calendar-reminders` (cron `Calendar:RemindersCron`, default 08:00 UTC, plus one run two minutes after start so a
restart after 08:00 does not lose the day). `Calendar:RemindersEnabled=false` turns it off (tests). The service method
`CalendarReminderService.SendDueRemindersAsync(today)` is directly testable. Birthdays notify 1 day before and on the
day, never the birthday person; dates notify all members `remindDaysBefore` days before. Idempotency is the
`calendar_reminder_logs` primary key (kind, target, space, occurrence date, daysBefore, recipient). Types
`birthday.upcoming` and `date.upcoming` are email eligible.

## ICS feed security
`GET/POST/DELETE /api/me/calendar-feed`. POST creates or rotates (32 random bytes, base64url); only the SHA-256 hash is
stored, so the URL is returned only by POST and GET reports just `enabled`. `GET /api/calendar/feed/{token}.ics` is
anonymous because calendar apps cannot send cookies; the token is the credential. Unknown or revoked tokens answer a bare
404 after the same hash lookup. Rate limited per IP (`Calendar:FeedRequestsPerMinute`, default 30). Contains Going/Maybe
events (30 days back, 365 ahead), shared birthdays and important dates, CRLF, 75 octet folding, escaped text, UTC times,
`VALUE=DATE` for all-day, stable UIDs.
