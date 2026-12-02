# Lists

One space module, `lists` (on by default for Personal, Couple, Friends and Family spaces), for checklists, bucket lists,
shopping and packing lists, custom lists and gift wishlists. URLs live under `/api/spaces/{id}/lists` and follow
`spaces-roles.md`: non-member 404 `not_found`, module disabled 404 `module_disabled`, missing role 403 `forbidden`.
Soft-deleted lists answer 404. Code: `api/src/Framily.Api/Modules/Lists`. Shared helpers: `Shared/Web/RequestValidation.cs`
and `Modules/Spaces/MemberAuthors.cs` (the author shape, the same as Expenses and Polls).

Every 400 is `application/problem+json` with `code` (`validation_failed` unless stated) and `errors{field:[message]}`.

## Kinds
`Checklist`, `BucketList`, `Wishlist`, `Shopping`, `Packing`, `Custom`. The kind cannot change after creation, because a
wishlist carries an owner and the privacy rules below depend on it. The kind only changes how the clients present the
list, apart from `Wishlist`, which is the only kind with an owner, reservations and the "received" flow.

## Data
- A list has a title (1..80), an optional description (at most 300), `itemCount`, `doneCount`, `currency` (always `EUR`, spaces have no currency setting), `createdBy`, `archivedAt`
  and `canManage`. `GET /lists/{listId}` adds `items` (all of them, ordered by position); list endpoints never include
  `items`.
- An item has text (1..200), note (at most 500), `url` (https only, no credentials, no whitespace, at most 500),
  `priceCents` (0 up to 100 000 000 000) with `currency`, `done`, `doneAt`, `doneBy`, `position`, `assignee`, `dueDate`
  (`YYYY-MM-DD`, 2000-01-01 up to 50 years ahead), `reservedBy`, `reservedByMe`, `createdBy` and `canManage`.
- `currency` is one of the supported expense currencies. A price without currency gets `EUR` because spaces have no
  default currency of their own; an item without price never has a currency.
- `PUT` on a list or item replaces the editable fields, so an omitted optional field is cleared.
- Items are ordered by `position`. A new item goes last. `POST /items/reorder` takes every item id of the list exactly
  once; unknown, missing or duplicate ids answer 400 (`invalid_order` for a set that differs from the stored one) and
  nothing changes. The list row is locked for the duration, so two concurrent reorders or adds cannot interleave.
- Positions are reassigned densely (0..n-1) on reorder and are not re-packed on delete.

## Permissions
| Action | Creator | Wishlist owner | Admin / Owner | Other member | Non-member |
|---|---|---|---|---|---|
| Create a list (or a wishlist for yourself) | yes | yes | yes | yes | 404 |
| Create a wishlist for another member (`wishlistOwnerUserId`) | n/a | n/a | yes | 403 | 404 |
| Read lists and items | yes | yes | yes | yes | 404 |
| Edit, archive, unarchive, delete a list | yes | yes | yes | 403 | 404 |
| Add an item | yes | yes | yes | yes | 404 |
| Edit or delete an item | item creator, list creator | yes | yes | 403 unless it is their own item | 404 |
| Tick an item (non-wishlist) | yes | yes | yes | yes | 404 |
| Mark a wishlist item received (`done`) | no | yes | no | 403 | 404 |
| Reserve or release a gift | no, always 403 | no, always 403 | yes | yes | 404 |

`canManage` on a list is true for the creator, the wishlist owner and Admin/Owner. On an item it is also true for the
item creator. An archived list is read-only: adding, editing, deleting, ticking, reordering and reserving answer 409
`list_archived`; it can be edited, unarchived and deleted. `GET /lists?archived=true` returns only archived lists, the
default returns only open ones; `kind=` filters by kind; paging is keyset, newest first, `limit` default 20 and at most 50.

## Limits
At most 100 lists per space (archived ones count, deleted ones do not) and 500 items per list; both answer 409
`limit_reached`. The checks run under a row lock on the space or list, so concurrent requests cannot exceed them.

## Wishlist privacy guarantee
A wishlist belongs to one member, the `wishlistOwner`. Other members add gift ideas and reserve gifts; the owner must
never find out which gifts are taken, by whom, or whether anything is reserved at all. This is the central rule of the
module and it is covered by tests in `ListsWishlistPrivacyTests`.

How it is kept:
- Reservations live in their own table (`list_reservations`, one row per item) and are only ever loaded when the viewer
  is not the wishlist owner (`ListViews.ItemsAsync`). For the owner the query is not even run, so there is no code path
  that can put a reserver into a response by mistake. Ownership, not role, decides: an Admin who owns the wishlist sees
  a clean list like anyone else, and an Admin of someone else's wishlist sees the reservations.
- For the owner `reservedBy` is null and `reservedByMe` is false on every item, and reserved items are serialised
  exactly like free ones. The owner's responses are byte for byte identical before and after a reservation.
- Reserving or releasing never touches `updatedAt` of the list or item, never changes counts or ordering, and never
  writes an audit row or a notification. There is deliberately no `list.item.reserved` audit action and no
  notification, so the surprise cannot leak through the notification centre, the push channel or the audit log that
  admins can read.
- The owner cannot call reserve or release at all: both answer 403 `forbidden` before the item is even looked up, so the
  answer is the same for reserved, free and unknown items. `409 already_reserved` is only reachable by non-owners.
- Marking an item received (`done`) is reserved for the owner and clears nothing: the reserver still sees their
  reservation, so they know the gift arrived.
- Account export of the owner contains their wishlist and its items but never a reservation. The export of a reserver
  contains their own reservations (`reservations`).
- Reserving is idempotent for the same user, `already_reserved` for anyone else, and only the reserver or an Admin/Owner
  can release it. Releasing an unreserved item is a no-op that answers 200.

`ownerOnlyView` on a list is true exactly when the viewer is its wishlist owner; clients use it to show the note
"Reservations are hidden from you so gifts stay a surprise". `wishlistOwner` is the owner's author object for wishlists
(null for other kinds).

## Notifications and audit
- `list.item_assigned` (in-app, category `lists`, see `notifications.md`) goes to the assignee when an item is created
  with an assignee or the assignee changes, never to the person who made the change. Payload
  `{spaceId, spaceName, listId, listTitle, itemText, by}`. Wishlist items cannot be assigned. Delivery failures are
  logged and never fail the request.
- Audit actions (all with `SpaceId`): `list.created`, `list.updated` (also used for unarchive), `list.archived`,
  `list.deleted`, `list.item.created`, `list.item.updated`, `list.item.deleted`, `list.item.done`. Reservations are not
  audited, see above.

## Calendar
Open items with a `dueDate` in lists that are neither archived nor deleted appear in the space calendar and in the
personal calendar as `type: "list_item"`: `{ id: itemId, spaceId, spaceName, title: itemText, start: dueDate, allDay: true,
listId }`, when the `lists` module is enabled for the space. They are not part of the ICS feed or the external calendar
sync: a to-do is not an appointment and would clutter other calendars.

## Account deletion and member removal
- Lists and items are shared artifacts. When an account is deleted, the person's reservations are deleted, items and
  lists they created stay with the creator anonymised (`Former member`), and assignee and done-by references are cleared.
- A wishlist owned by the deleted account is deleted with its items and reservations, because it only had meaning for
  that person.
- Removing a member (or a member leaving) deletes their reservations in that space and archives the wishlists they owned
  instead of deleting them; their other lists stay. The creator shows as a former member.
- Export (`/api/accounts/me/export`, module `Lists`) contains the lists the user created or owns, the items they
  created, own on a wishlist or are assigned, and their reservations.
