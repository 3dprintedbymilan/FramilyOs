# Couple space

The `couple` module adds a relationship hub to spaces of type `Couple`: together-since date and milestones, a shared timeline, private notes, date night ideas and an overview. It is epic #15 (issues #97 to #102). All routes live under `/api/spaces/{id}/couple`.

## Availability

- The module key is `couple`. It is a default module of Couple spaces only.
- Every route is guarded twice: the normal space module check and `CoupleSpaceOnlyFilter`. In a space that is not of type `Couple` all routes answer `404 module_disabled`, even if someone switches the module on with `PUT /modules/couple`.
- Space rules are unchanged: non-members get 404 `not_found`, there is no role above Member needed.
- Planning a date night also needs the `events` module (404 `module_disabled` otherwise).

## Relationship info and milestones (#97)

- `PUT /couple` replaces `startDate` (`YYYY-MM-DD`, from 1900-01-01 up to today) and `nickname` (max 40). A missing or null field clears it. The partner gets `couple.info_updated` only when a value changed.
- Setting the start date creates exactly one Calendar `ImportantDate` (title `Anniversary`, kind `Anniversary`, yearly, reminder 7 days before). Its id is kept on `couple_infos.AnniversaryDateId`. Changing the date updates that row, clearing the date soft deletes it. That is how the anniversary reaches the calendar, the personal calendar, the ICS feed and the Calendar reminder job without duplicating anything.
- Milestones are computed, never stored: 100, 200, 365, 500, 1000 and 2000 days after the start date plus every yearly anniversary (1 to 100 years). Keys are `days-N` and `years-N`; `label` is an English fallback, clients localise from the key. A day mark that falls on the same date as a yearly anniversary is shown once, as the anniversary. In practice `days-365` therefore only appears when a leap day lies between start and the first anniversary. A start on 29 February has its anniversary on 28 February in common years.
- `milestones` in the response lists every reached milestone followed by the next three upcoming ones. A milestone dated today counts as reached with `daysUntil: 0`.
- `couple.milestone_upcoming` is sent to both partners 7 days, 1 day and 0 days before each day-based milestone (yearly anniversaries are covered by the calendar reminder of the Anniversary date). The `CoupleReminderJob` runs on the same schedule as the calendar reminders (`Calendar:RemindersCron`, `Calendar:RemindersEnabled`). It is idempotent through `calendar_reminder_logs` (kind `milestone`, target = the space id, `OccursOn` = the milestone date). Archived spaces and spaces with the module switched off are skipped.

## Timeline (#98)

- Entries have title (1 to 100), body (max 2000), a date, a kind (`Moment`, `Trip`, `Milestone`, `Photo`, `Note`) and up to 10 Memories `MediaItem` ids that must exist in the same space and not be deleted.
- Entries return `mediaItemIds` and `media: [{id, thumbnailUrl}]` (signed thumbnail URL like Memories, the image itself when no thumbnail exists, null for videos without one). Either partner can edit or delete any entry. Delete is a soft delete.
- The list is keyset paged (newest date first, ties by id). `?include=milestones` returns a merged feed: items carry `type: "entry"` or `type: "milestone"`. Reached milestones are placed by date and each milestone appears on exactly one page.
- `couple.timeline_added` goes to the partner. For entries of kind `Note` the payload carries no title.

## Private notes (#99) - the secrecy guarantee

The partner can never learn that a `Mine` note exists. This is enforced in one place: every note query goes through `NotesVisibleTo`, which only returns `Shared` notes or notes whose author is the caller.

- A `Mine` note of someone else answers 404 `not_found` for read, update and delete. The answer is byte-for-byte the same as for an id that does not exist (the tests compare them).
- Lists never contain them, and no endpoint counts them: the overview `sharedNotesCount` counts `Shared` notes only.
- The space Owner and Admins get no special access. There is no admin or moderation route for notes.
- The export of an account contains only notes the account wrote. Notes are not part of any search, calendar, feed or notification.
- Titles and bodies are encrypted at rest with ASP.NET Data Protection (purpose `Framily.Couple.Notes.v1`, keys stored in the database like the calendar and push secrets). The columns are `TitleCipher` and `BodyCipher`; notes are therefore not searchable by the database.
- Audit never contains a title or body. Private notes leave no audit trail at all, because even an action name would reveal that a private note exists. Only the moment a note becomes shared is audited as `couple.note.shared` (id only, no details).
- No notification is sent for notes.
- Notes are hard deleted (no soft delete), so deleted content is really gone.
- Only the author can edit, delete or switch a note between `Mine` and `Shared`. The partner may read a `Shared` note but gets 403 when trying to change it. The web app should ask for confirmation before sharing; the API does not need a second call.
- A user can keep at most 1000 notes.
- Leaving or being removed deletes the person's `Mine` notes and keeps their `Shared` notes with the author set to none (shown as "Former member"). Deleting the account deletes all notes of that person.

## Date nights and the shared calendar (#100)

- Ideas carry `currency` (always `EUR`) next to `estimatedCostCents`. Ideas have status `Idea`, `Planned` or `Done`. `POST .../plan` creates a normal Events module event in the space (end = start + `durationMinutes`, default 120, 15 to 1440), marks both members as Going, links `eventId` and notifies the partner with the usual `event.invited`. `POST .../done` records an optional rating of 1 to 5.
- The linked event is the source of truth. When it is deleted the idea is reported as `Idea` again with `eventId` and `plannedFor` null (computed when reading, no write needed), and it can be planned again.
- `GET .../date-nights/random` returns a random idea or 204. Date night events appear in the existing space calendar as events.

## Overview (#101)

`GET /couple/overview` returns the info, the next 5 upcoming items of the next 120 days (calendar events and dates from the Calendar queries plus computed milestones; the Anniversary date is replaced by the computed anniversary milestone to avoid a duplicate), the last 3 timeline entries, the number of ideas, the next planned date night, the last time a date night was done and the number of shared notes.

## Guardrails (#102)

- A Couple space has exactly two members. A third person joining gets 409 `couple_full`.
- A person can be an active partner in one Couple space only. Creating or joining a second one answers 409 `already_in_couple`. A space that is archived does not count.
- Archive: `spaces.ArchivedAt`. An archived space is read-only for every module. The `SpaceAccessFilter` answers 409 `space_archived` to every non-GET/HEAD request, except endpoints marked `AllowWhenArchived` (leaving a space and deleting your own note). Archived spaces also refuse new members (the invite is reported as invalid). `archivedAt` and `status` (`Active` or `Archived`) are part of the space detail and summaries.
- The space is archived when a partner leaves, is removed, deletes the account, or ends the relationship (`POST /couple/end`, either partner, no body). The other partner gets `couple.ended` (neutral text, no name). The shared Anniversary date is soft deleted so it disappears from calendars and feeds.
- What the remaining partner can do: read everything, export their own data through the account export, and leave. Leaving as the last member deletes the space and its content. An Owner may leave an archived space without transferring ownership first. There is no separate "delete space" route on purpose: deleting would also destroy the other partner's private notes before they could export them.
- After the space is archived both people can start or join a new Couple space.

## Notifications, preferences, audit

- New preference category `couple` (in app on, email off, push on for devices like the others). Types: `couple.info_updated`, `couple.milestone_upcoming`, `couple.ended`, `couple.timeline_added`. They also have push and email text in English and Dutch without gendered wording.
- Audit actions: `couple.updated`, `couple.ended`, `couple.timeline.created|updated|deleted`, `couple.datenight.created|updated|deleted|planned|done`, `couple.note.shared`. Titles, bodies and note contents are never audited.

## Where things live

| Area | Files |
| --- | --- |
| Entities, rules, migration `CoupleSpace` | `Modules/Couple/CoupleModel.cs` |
| Endpoints | `CoupleModule.cs`, `CoupleTimeline.cs`, `CoupleNotes.cs`, `CoupleDateNights.cs` |
| Milestone maths | `CoupleMilestones.cs` |
| Archive, anniversary sync, removal hook, export and delete | `CoupleLifecycle.cs` |
| Reminders | `CoupleReminders.cs` |
| Tests | `Couple*Tests.cs`, routes in `RouteRegistry.cs` |
