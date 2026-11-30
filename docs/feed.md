# Feed

Module key `feed` (on by default for Couple, Friends, Family and Festival spaces). All URLs live under
`/api/spaces/{id}/feed/...` and follow the rules in `spaces-roles.md`: non-member 404 `not_found`, module disabled
404 `module_disabled`, missing role 403 `forbidden`. Deleted posts and comments are hidden everywhere (404).

## Permissions
| Action | Author | Admin / Owner | Other member | Non-member |
|---|---|---|---|---|
| Create post / comment, react | yes | yes | yes | 404 |
| Read posts, comments | yes | yes | yes | 404 |
| Edit own post / comment | yes | 403 (not the author) | 403 | 404 |
| Delete post / comment | yes | yes (moderation) | 403 | 404 |

Deleting a post is a soft delete (`DeletedAt`). Its comments are soft-deleted, its reactions are removed, and its
image objects are deleted from storage. Audit actions: `feed.post_created`, `feed.post_edited`, `feed.post_deleted`,
`feed.comment_created`, `feed.comment_deleted` (each with `SpaceId` and the actor).

## Reactions
Exactly six emojis are allowed: heart (with variation selector), face with tears of joy, thumbs up, face with open
mouth, crying face, party popper. Anything else answers 400 `invalid_emoji`. One reaction per user, emoji and target
(unique index); PUT and DELETE are idempotent.

## Pagination
Keyset pagination, no offsets. Posts are ordered by `(createdAt desc, id desc)`, comments by `(createdAt asc, id asc)`.
`limit` defaults to 20 and is clamped to 1..50. The `nextCursor` is an opaque base64url string (ticks and id of the last
item), null on the last page; a malformed cursor answers 400. Index: `feed_posts (SpaceId, CreatedAt desc, Id desc)`
filtered on `DeletedAt IS NULL`. Reactions and comment counts are fetched with one grouped query per page.

`GET /api/feed/updates` pages the same way over all spaces the caller belongs to where `feed` is enabled and returns
`{ post, spaceName }` items.

## Storage keys
`POST /api/spaces/{id}/media/upload-url` (Member, no module needed) returns a presigned PUT for
`spaces/{spaceId}/{userId}/{guid-n}`. A post only accepts keys that start with `spaces/{spaceId}/{callerUserId}/`, have a
32 hex character id, are unique, not used by another post, and exist in storage (`IMediaStorage.ExistsAsync`).
Responses carry 15 minute presigned GET urls. Account deletion removes the user's posts, comments, reactions and image
objects; the export lists their posts, comments and reactions.
