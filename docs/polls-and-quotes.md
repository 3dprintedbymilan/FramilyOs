# Polls and quotes

Two space modules: `polls` (on by default for Friends and Festival spaces) and `quotes` (Personal, Couple, Friends and
Family). URLs live under `/api/spaces/{id}/polls` and `/api/spaces/{id}/quotes` and follow `spaces-roles.md`:
non-member 404 `not_found`, module disabled 404 `module_disabled`, missing role 403 `forbidden`. Soft-deleted polls and
quotes answer 404. Code: `api/src/Framily.Api/Modules/Polls` and `Modules/Quotes`. Shared helpers: `Shared/Web/RequestValidation.cs`
(`ValidationFailure`, `KeysetCursor`, `InputText`) and `Modules/Spaces/MemberAuthors.cs` (author shape, the same as
Expenses).

Every 400 is `application/problem+json` with `code` (`validation_failed` unless stated) and `errors{field:[message]}`.
Option fields are reported as `options[i].text` / `options[i].date`; on `POST /options` as `text` or `date`.

## Permissions
| Action | Creator | Admin / Owner | Other member | Non-member |
|---|---|---|---|---|
| Create a poll or quote, read, search, list | yes | yes | yes | 404 |
| Vote, change or clear own vote, favorite | yes | yes | yes | 404 |
| Add an option | yes | yes | only when `allowAddOptions`, else 403 | 404 |
| Edit, close, reopen, delete a poll, remove an option | yes | yes | 403 | 404 |
| Edit or delete a quote | yes | yes | 403 | 404 |

`canManage` is true for the creator and for Admin/Owner. A creator whose account was deleted is gone, so only
Admin/Owner can manage that item.

## Polls
- `kind` is `Single` or `Multiple`, `optionType` is `Text` or `Date`. Kind, option type and `anonymous` cannot change
  after creation. `allowAddOptions`, question, description and `closesAt` can.
- Create: question 1..200, description at most 500, 2..12 options. Text options 1..100 characters, distinct after
  trimming and ignoring case. Date options are `YYYY-MM-DD`, distinct, not before 2000-01-01, not more than one day in
  the past and at most 10 years ahead. `closesAt` must be in the future (at most 10 years). Lengths are UTF-16 units
  after trimming. NUL characters and unpaired surrogates are rejected with 400.
- `PUT /polls/{id}` replaces question, description and `closesAt` (null clears it); `allowAddOptions` is kept when
  omitted. A `closesAt` equal to the stored value is accepted even when it has passed, so editing the question of an
  expired poll works; any other past value is rejected.
- `isClosed = closedAt != null || (closesAt != null && closesAt <= now)`, evaluated with `TimeProvider` (tests move a
  fake clock). `GET /polls?status=open|closed|all` (default `open`, case-insensitive, other values 400) uses the same
  rule in SQL. Newest first by `createdAt` then id, keyset cursor (`ticks.id`), `limit` default 20, clamped to 1..50.
- Close sets `closedAt` (idempotent, the first timestamp is kept). Reopen clears `closedAt` and also clears `closesAt` when
  it is in the past. Results stay visible on closed polls.
- Adding an option: 409 `too_many_options` at 12, 409 `poll_closed`, 400 when it duplicates an existing option or does
  not match the poll type. Removing: 409 `poll_closed`, 409 `option_has_votes`, 409 `min_options` (a poll keeps at least 2).
  Options keep their creation order (`position`); the order never depends on votes.

## Voting rules
- `PUT /polls/{id}/vote {optionIds}` replaces the caller's whole choice. Single needs exactly 1 id, Multiple 1..12
  distinct ids (400 `validation_failed` on `optionIds` for an empty list, duplicates, more than one on Single or more
  than 12). An id that is not an option of this poll, or not a GUID, is 400 `invalid_option`. `DELETE /vote` clears the
  caller's votes. Both answer 409 `poll_closed` on a closed poll and 200 with the poll otherwise.
- Race safety: every vote, clear, option add and option removal runs in one transaction that first takes a row lock on
  the poll (`SELECT ... FOR UPDATE`), re-reads the poll, deletes the caller's votes and inserts the new set. Parallel
  requests of one person therefore apply one after another and leave exactly one submitted set (a Single poll never holds
  two votes of one user); closing cannot interleave with a vote either. The unique index on `(PollId, OptionId, UserId)` is
  the safety net (a violation answers 409 `conflict`).
- `voteCount` per option, `totalVoters` (distinct people), `myOptionIds` and `votedByMe` are computed with grouped queries
  for the whole page (no per-poll queries). `voters` lists at most 50 people per option in vote order (`createdAt`, id),
  each as an author; `voteCount` stays exact.

## Anonymity guarantees
For an `anonymous` poll the API never returns who voted:
- `voters` is always `[]`; the vote query for voters is not even run.
- Only the caller's own choice is returned (`myOptionIds`, `votedByMe`). Counts and `totalVoters` are aggregates.
- Options are ordered by creation position, never by votes or vote time, and nothing else is ordered by voter data.
- Votes are not audited and do not notify anybody, so no log or notification names a voter.
- Members who vote get no timestamp back. The personal data export of the voter lists their own votes (their own data).
A poll with a single voter naturally shows 1 vote to everybody; anonymity hides identity, not small numbers.

## Quotes
- Create and `PUT` (full replacement) take `text` 1..500, `attributedToName` 1..60, `attributedToUserId`, `saidOn`
  (`YYYY-MM-DD`, 1900-01-01 up to tomorrow) and `context` at most 300. When `attributedToUserId` is given the name is
  cleared and the member is shown (`attributedTo`); the user must be a current member of the space (an unchanged,
  already stored attribution to a former member may be kept while editing). Otherwise `attributedToName` is shown.
- `GET /quotes` order: `saidOn` descending, quotes without a date last, then `createdAt` descending, then id. Keyset
  cursor `dayNumber|n.ticks.id`, `limit` default 20, 1..50.
- Filters: `attributedTo` (member user id), `favorites=true` (the caller's favorites) and `search`.
- `GET /quotes/random` answers 200 with a random quote of the space or 204 without a body when there are none
  (`ORDER BY random()`, fine at the size of a space).
- Favorites: `PUT/DELETE /quotes/{id}/favorite` are idempotent 204s per user. The insert is `INSERT ... ON CONFLICT DO NOTHING`
  on the key `(QuoteId, UserId)`, so parallel calls keep one row. `favoriteCount` and `favoritedByMe` are batched per page.

## Search rules
- `search` is trimmed and must be 2..100 characters (else 400 on `search`). It matches the quote text, context, the free
  text name and the display name of the attributed member, case-insensitively (`ILIKE`).
- Wildcards are neutralised: `\`, `%` and `_` in the term are escaped and the statement uses `ESCAPE '\'`, so a literal `%`
  or `_` matches only itself and `%%` or `__` match nothing unless the text contains them. The term is always a bound
  parameter (never concatenated into SQL). NUL characters answer 400.
- There is no trigram index (that needs the `pg_trgm` extension); the filtered keyset index on `(SpaceId, SaidOn DESC,
  CreatedAt DESC, Id DESC)` bounds the scan to one space, which is small for a family or friends group.

## Account deletion and leaving
- Deleting an account deletes the user's votes and quote favorites. Polls and quotes they created are kept with
  `createdById` set to null (authors read `{userId: null, displayName: "Former member", hasAvatar: false,
  isFormerMember: true}`). Quotes attributed to that member keep their text, get `attributedToUserId` null and their last
  known display name as `attributedToName` (at most 60 characters). Vote counts and `totalVoters` drop accordingly. The
  foreign keys use `ON DELETE SET NULL` (creator, attribution) and `CASCADE` (votes, favorites) as a safety net.
- Removing a member or leaving keeps everything: votes, polls, quotes and favorites stay and count; the person is shown
  with `isFormerMember: true` (display name kept). They cannot reach the space any more.
- Export (`GET /api/accounts/me/export`): `Polls` with `polls` (created) and `votes` (question and option text or date),
  `Quotes` with `quotes` (created or said by the user, with `createdByMe` and `saidAboutMe`) and `favorites`.
- Privacy note: deleting an account anonymises, not erases, the polls and quotes the person created in a space, because
  they are shared artifacts that other members voted on or favorited.

## Notifications and audit
`poll.created` goes to every other current member of the space (never the creator, never former members), payload
`{pollId, question, spaceName, createdBy}`, in-app only. It is written through `INotifier` after the poll was saved and a
failure is logged, never raised. Quotes do not notify. Audit actions (with `SpaceId`): `poll.created`, `poll.updated`,
`poll.closed`, `poll.reopened`, `poll.deleted`, `quote.created`, `quote.updated`, `quote.deleted`. Close and reopen are
only audited when they change something.

## Tests
`PollsCreateTests`, `PollsVoteTests`, `PollsManageTests`, `QuotesTests`, `PollsQuotesAccountTests` (Testcontainers
PostgreSQL; the clock is `ApiFactory.Clock`, an offset on the system time), plus the route registry rules and the
input-validation sweeps in `RouteSecurityTests` and `InputValidationTests`.
