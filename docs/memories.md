# Memories

Module key `memories` (on by default for Personal, Couple, Friends, Family and Festival spaces). URLs live under
`/api/spaces/{id}/memories/...` and follow `spaces-roles.md`: non-member 404 `not_found`, module disabled 404
`module_disabled`, missing role 403 `forbidden`. Soft-deleted media and albums answer 404 everywhere and never show up
in the timeline, album listings, album counts, covers or highlights.

## Permissions
| Action | Uploader / album creator | Admin / Owner | Other member | Non-member |
|---|---|---|---|---|
| View timeline, media, albums, highlights | yes | yes | yes | 404 |
| Upload (register) media, create album | yes | yes | yes | 404 |
| Add own media to any album of the space | yes | yes | yes | 404 |
| Edit caption / date, move media between albums, delete media | yes | yes | 403 | 404 |
| Move someone else's media | n/a | yes | 403 | 404 |
| Edit, set cover, delete album (with or without its media) | yes | yes | 403 | 404 |
| Request removal of a photo or video | yes | yes | yes | 404 |

`canManage` in `Media` and `Album` tells a client whether the caller may edit or delete.

## Consent and deletion policy
- The uploader is responsible for having the right to share what they upload.
- Any member can ask for the removal of media they appear in (`POST /media/{id}/removal-request`). The uploader and all
  Admin and Owner members get a `memory.removal_requested` notification (the requester never notifies themselves). One
  pending request per member and media; asking twice answers 409 `already_requested`. The request does not delete
  anything by itself: the uploader or an Admin/Owner deletes the media.
- Admin and Owner can delete any media or album of the space.
- Removing a member does not remove their media: it stays in the space unless they deleted it first or an Admin deletes
  it. Their `uploadedBy` still resolves and they no longer manage it.
- Deleting an account deletes the user's media and its storage objects, their removal requests and the albums they
  created. Media of other people in those albums is kept and becomes unfiled (nothing is transferred). The export
  (`GET /api/accounts/me/export`, key `Memories`) lists the user's media metadata, albums and removal requests.
- Objects are private. They are only reachable through short-lived (15 minutes) presigned GET urls generated per
  response for `url` and `thumbnailUrl`.

Deleting media is a soft delete (`DeletedAt`) plus a best effort removal of the media and thumbnail objects (failures
are logged), and clears the media as album cover. Deleting an album soft-deletes it; `deleteMedia=false` (default)
unfiles its media, `deleteMedia=true` also soft-deletes the media and removes their objects.
Audit actions (with `SpaceId`): `memory.album_created`, `memory.album_updated`, `memory.album_deleted`,
`memory.media_added`, `memory.media_updated`, `memory.media_deleted`, `memory.removal_requested`.

## Upload flow and purposes
1. `POST /api/spaces/{id}/media/upload-url` `{contentType, sizeBytes, purpose?}` (any member, module independent):
   - `post` (default, omitted): JPEG, PNG, WebP, HEIC up to 15 MB (unchanged).
   - `memory`: images as above up to 15 MB, videos MP4, QuickTime, WebM up to 500 MB (`StorageOptions.MaxVideoBytes`).
   - `memory-thumbnail`: `image/jpeg` or `image/webp` up to 1 MB.
   - Anything else: 400 on `purpose`.
2. The client PUTs the file to the returned `url` with `Content-Type` and the returned `headers`.
3. `POST /memories/media` registers it. Keys follow `spaces/{spaceId}/{callerUserId}/{32-hex}`, must exist in storage and
   cannot be used twice (media, thumbnails, feed post images, event covers all share one key space; the feed and event
   endpoints also reject a key already used by media).

Registration rules: `contentType` in the allow-list for its kind (derived from the type), `takenAt` defaults to now and
may not be before 1900 or more than one day in the future, caption at most 500 characters, `albumId` must be an album of
this space, width and height 1 to 20000, `durationSeconds` 0 to 86400 and only for videos, `thumbnailKey` follows the
same prefix rules and differs from `key`.

## Partial update (`PUT /media/{id}`)
The body is read as a raw JSON object, so "field absent" and "field is `null`" can be told apart. Property names are
case-insensitive.
- `caption`: absent keeps, `null` or blank clears, text (trimmed, at most 500) replaces.
- `takenAt`: absent keeps, an ISO date replaces; `null` is a 400 (a media item always has a date).
- `albumId`: absent keeps, `null` unfiles, a GUID moves it (album must exist in the space).
`PUT /albums/{id}` works the same way: `title` absent keeps (must not be null or blank), `description` and
`coverMediaId` absent keep and `null` clears; `coverMediaId` must be media in that album.

## Pagination
Keyset pagination with an opaque cursor (`nextCursor`, null on the last page). Media are ordered by `takenAt` then `id`,
newest first by default and `order=asc` for oldest first, limit default 30, max 60 (values below 1 become 1). Filters:
`albumId`, `unfiled=true` (not together with `albumId`), `from` (inclusive) and `to` (exclusive) on `takenAt`. Albums
are ordered by `updatedAt` then `id`, newest first, limit default 20, max 50. An album's `updatedAt` also moves when
media is added to it, removed from it or moved in or out. Indexes: `(SpaceId, TakenAt desc, Id desc)` and
`(AlbumId, TakenAt desc, Id desc)` on media, `(SpaceId, UpdatedAt desc, Id desc)` on albums, all filtered on
`DeletedAt IS NULL`.

Album `mediaCount` and `coverUrl` are computed for the whole page in one query. The cover is the thumbnail (or the
image) of `coverMediaId`, otherwise the newest image of the album; a video cover without thumbnail falls back to the
newest image, and an album without images has `coverUrl` null.

## Highlights
`GET /highlights` returns at most 6 images (never videos), newest `takenAt` first, with thumbnails when available.

## Storage keys
Media objects live at `spaces/{spaceId}/{uploaderUserId}/{guid}`; thumbnails use the same pattern with their own key.
Tables: `memory_media`, `memory_albums`, `memory_removal_requests` (unique per media and requester while unresolved).
