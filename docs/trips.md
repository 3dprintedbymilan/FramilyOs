# Trips

Module key `trips` (already in the default modules of every space type). Epic #16; issues #103 (trips and itineraries), #104 (bookings and budget), #105 (packing lists), #106 (festival schedules), #107 (restaurant wishlist).

Conventions are those of Lists and Polls: non-member 404, module disabled 404 `module_disabled`, archived space read-only (409 `space_archived`), ProblemDetails with `code`, validation errors under `errors`, soft deletes, keyset cursors, camelCase JSON, audit entries with the space id.

## Trips

A trip belongs to a space and has participants (space members who go along). The creator is always a participant on creation; `participantUserIds` may add other members (they get a `trip.invited` notification).

- Status is stored as `Planning`, `Booked` or `Cancelled`. `Ongoing` and `Done` are computed from the dates (a trip without an end date lasts one day) and never stored, because a stored value would go stale without a job. A cancelled trip stays cancelled whatever the dates. `PUT` accepts only `Planning` or `Booked` for `status`; cancelling has its own action so that it can be restricted to managers and notified.
- Dates are optional, `endDate` needs `startDate`, the span is at most 60 days inclusive.
- `sortDate` is stored (start date, or the creation date for undated trips) only so that listing can use a keyset index. `GET /trips?when=upcoming` returns Planning, Booked and Ongoing trips soonest first; `when=past` returns Done and Cancelled newest first; without `when` everything newest first. `status` takes a comma separated list and overrides the status part of `when`.
- Permissions: any member creates; participants, the creator and Admin/Owner edit; only the creator and Admin/Owner delete, cancel and add or remove other participants. Members always join and leave themselves. `canManage` means delete/cancel/participants, `canEdit` means participant or manager.
- Changing dates or destination notifies the other participants (`trip.updated`, `change` is `dates`, `destination`, `dates_and_destination` or `cancelled`).
- Deleting a trip soft deletes it and its packing lists.
- Limit: 100 trips per space (409 `limit_reached`).
- The currency of a trip cannot change once a booking has a cost; bookings must use the trip currency, because the budget adds costs up without conversion.

## Itinerary

Items belong to a day. `GET /itinerary` returns `{days:[{day, items}]}` for the days that have items, ordered by day, then untimed items, then start time, then position. Times are wall-clock times at the destination (`HH:mm`), not instants, so they are never converted. When the trip has dates the day must fall within them; later date changes do not rewrite existing items. Reorder takes every item id of one day and renumbers positions under a row lock on the trip, so two people reordering cannot interleave. Position only decides between items with the same start time (or no time). Limit 300 items per trip.

## Bookings and budget

Everybody in the space can read bookings and the budget; only participants and managers change them. The confirmation code is stored as typed and is returned only to participants of that trip: Admin and Owner who did not join get `null`, even though they may edit the booking. A non-participant who edits a booking cannot change the code (the field is ignored), so an admin cannot overwrite or clear it. Codes are never written to the audit log (audit details hold kind and title only) and are part of the data export of the creator.

Sharing a booking as an expense (`POST .../share-expense`) goes through the same `ExpenseWriter` as `POST /expenses`, so balances, notifications and audit stay in the Expenses module. The payer is the booking's payer or the caller, the split is even over `splitAmong` (default the trip participants), the date is today. The link is stored on the booking; when the expense is soft deleted the booking reads as unshared and can be shared again. Editing the cost afterwards does not touch the expense.

Budget: `spentCents` is the sum of costs of bookings that are not cancelled (Idea and Booked count).

## Deleting accounts and removing members

The creator of a trip is shown as Former member after the account is gone. Participation is removed. A trip whose only participant was its creator is deleted with the account (with its packing lists). The export lists trips, itinerary items and bookings the user created, including confirmation codes.
Removing a member from a space removes their participation in that space's trips.

## Packing lists

Packing reuses the Lists engine instead of a second one: a packing list is a list of kind `Packing` with a `tripId`, and `tripId` is part of every list response. Checking items off, adding, reordering and archiving all use the normal Lists endpoints, which any member of the space may call. The trip routes are conveniences: `GET /trips/{id}/packing` returns the trip's lists with their items (as a page without a next cursor), `POST /trips/{id}/packing` creates an empty one, `POST /trips/{id}/packing/from-template` creates one prefilled from a static template (`beach`, `city`, `camping`, `winter`, `festival`). Template names and items are in code (`PackingTemplates`) in English and Dutch and follow the locale stored on the caller's profile. Creating a list needs participant or manager rights on the trip and counts toward the 100 lists per space limit of Lists. Deleting a trip deletes its packing lists; the trip counts show `packingItems` and `packedItems`.

## Restaurant wishlist

A space level list, optionally tied to a trip (`tripId`). Anyone creates; the creator and Admin/Owner edit or delete; every member can mark a restaurant visited, favourite it or unfavourite it, because the list is meant to be shared. `PUT /restaurants/{id}/visited` takes an optional date (default today, not in the future) and rating 1 to 5. `PUT /restaurants/{id}` can send `status: "Wishlist"` to take a restaurant back from visited (clearing date and rating); `Visited` can only be set through the visited action. Search needs two characters and matches name, cuisine, city and notes case insensitively, with `%`, `_` and `\` escaped so that they are literal. `GET /restaurants/random` picks from the wishlist only and answers 204 when it is empty. Favourites answer with the updated restaurant. Limit: 200 per space.
Removing a member or deleting an account deletes their favourites; the restaurants stay with the creator shown as Former member.

## Festivals

A festival is a space-level schedule of acts, optionally linked to a trip. Any member can add acts and mark the ones they want to see; only the creator of a festival or act, or an Admin/Owner, can edit or delete it. Wants are stored with INSERT ON CONFLICT DO NOTHING so a double tap is harmless.

Clashes are computed per caller: an act clashes with another act the caller wants when the time ranges overlap (start < other end and other start < end). Acts without an end time are assumed to last 60 minutes, because festival line-ups rarely publish end times and a zero-length act would never clash. Acts that only touch (one ends when the next starts) do not clash.

An act must start between one day before the festival starts and two days after it ends, since late-night sets run past midnight. An act lasts at most 24 hours and a festival at most 14 days. Limits: 20 festivals per space, 400 acts per festival (409 limit_reached). The group view only lists acts that at least one member wants, so it reads as the shared plan.

Removing a member drops their wants in that space; deleting an account drops their wants and anonymises the festivals and acts they created.

## Calendar, ICS feed and reminders

Trips with dates are multi-day all-day items of type trip (end is exclusive, like the other all-day items) that every member of the space sees, because the dates are planning information for the whole group. Itinerary items with a start time are trip_item entries and only participants get them, since the details of a day are for the people going. Their times are floating wall-clock values without a zone, matching how the itinerary stores them. Festivals show as one all-day festival item per festival. Cancelled and deleted trips are left out, and a space with the trips module off shows none of the three types.

The ICS feed only contains trips the owner of the feed participates in, as all-day events without itinerary details, so a subscription URL that leaks reveals as little as possible.

The daily reminder job sends trip.reminder 7 and 1 days before the start date to participants of non-cancelled trips. It reuses the calendar reminder log keyed by trip, date and recipient, so running the job twice, or after a restart, never sends a reminder twice.

The group view returns items of the form act plus members, where act is the same act view as in the schedule (including clashes computed for the caller), so a client can render both lists with one component.
