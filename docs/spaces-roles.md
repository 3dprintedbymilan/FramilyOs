# Spaces: roles and permissions

A space has members with one of three roles: `Owner`, `Admin`, `Member`. There is exactly one Owner per space.
Authorization is enforced on the server by one endpoint filter (`SpaceAccessFilter`, applied with
`RequireSpaceRole(...)` / `RequireSpaceModule(...)`). Handlers read the resolved membership with
`http.GetSpaceMembership()`. Nothing is cached: removing a member or changing a role takes effect on the next request.

Rules for every space-scoped URL (`/api/spaces/{id}/...`):
- Not signed in: 401.
- Signed in but not a member (or the space does not exist): 404 `not_found`, never 403, so existence is not revealed.
- Member without the required role: 403 `forbidden`.

## Role matrix
| Action | Owner | Admin | Member | Non-member |
|---|---|---|---|---|
| View space, members, modules | yes | yes | yes | 404 |
| Edit name/description, toggle modules | yes | yes | 403 | 404 |
| Create/list/revoke invites | yes | yes | 403 | 404 |
| Remove Member | yes | yes | 403 | 404 |
| Remove Admin | yes | 403 | 403 | 404 |
| Change roles, transfer ownership | yes | 403 | 403 | 404 |
| Leave | conditional | yes | yes | 404 |

Details:
- Nobody can remove or change the role of themselves (use leave / transfer): 400 `invalid_target`.
- A member removed by an admin cannot rejoin with any invitation created before the removal (404 `invite_invalid`); a new invitation works. Leaving on your own does not block rejoining. See `docs/security-testing.md`.
- The Owner cannot be removed by anyone else. Only transfer ownership moves the Owner role; the old Owner becomes Admin.
- Leave: an Owner with other members gets 409 `last_owner` and must transfer first. A sole Owner leaving deletes the space.
- Deleting an account hands each owned space to the longest-standing Admin (else Member), or deletes it if the user was alone.

## Member limits
`Personal` = 1 member, `Couple` = 2 members, other types unlimited. Joining a full space answers 409 `space_full`.
The check runs while the space row is locked (`SELECT ... FOR UPDATE`), so parallel joins cannot exceed the limit.

## Invites
- Codes are 18 random bytes (base64url). Only the SHA-256 hash is stored; the code is returned once at creation.
- Consumption is one atomic `UPDATE ... WHERE usedCount < maxUses AND revokedAt IS NULL AND expiresAt > now`
  inside the join transaction, so parallel joins cannot overspend.
- Invalid, expired, revoked and used-up codes all answer 404 `invite_invalid` with an identical body.
- A signed-in member opening an invite to their own space gets 200 without consuming a use.
- `GET /api/spaces/invites/{code}` (anonymous allowed, rate limited) returns `spaceName`, `type`, `memberCount`,
  `inviterDisplayName` and `alreadyMember`. `alreadyMember` is true only when the caller is signed in and already a member
  of the invite's space; in that case the preview answers 200 even when the invite is used up or expired (so the page a
  new registrant lands on after a single-use invite was consumed still works). A revoked or unknown code is always
  404 `invite_invalid`, also for members. Anonymous callers and non-members see exactly the old behaviour.
- `POST /api/accounts/register` accepts a space invite code as `inviteCode`: the user is created and joined in one
  transaction (Accounts calls `ISpaceInviteRegistration`, implemented by the Spaces module). If the join fails
  (for example the space is full) the whole registration is rolled back. The answer is `201 {id, spaceId}` where
  `spaceId` is the joined space (null for platform or bootstrap invites).
- Removing a member (admin removal, leave) deletes their event RSVPs and exclusions in that space in the same
  transaction (`ISpaceMemberRemovalHook`, implemented by the Events module).

## Modules
Eleven module keys exist (`feed`, `events`, `memories`, `calendar`, `expenses`, `polls`, `lists`, `quotes`, `trips`,
`games`, `wrapped`). Defaults depend on the space type and are written as rows when the space is created. A missing
row falls back to the type default, so adding a key later needs no data migration.

Future modules protect their endpoints like this:

```csharp
routes.MapGroup("/api/spaces/{id:guid}/feed")
    .RequireAuthorization()
    .RequireSpaceModule("feed");              // member + module enabled, else 404 module_disabled
```

Pass a role as second argument (`RequireSpaceModule("feed", SpaceRole.Admin)`) when needed. The route parameter must be
named `id`. Outside HTTP, inject `ISpaceAccess`.

## Audit
Every mutation records an `IAuditLog` entry with `SpaceId`: `space.created`, `space.updated`, `space.module_changed`,
`space.invite_created`, `space.invite_revoked`, `space.member_joined`, `space.member_removed`, `space.member_left`,
`space.role_changed`, `space.ownership_transferred`.
