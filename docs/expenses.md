# Expenses

Module key `expenses` (on by default for Couple, Friends, Family and Festival spaces). URLs live under
`/api/spaces/{id}/expenses`, `/settlements` and `/balances` and follow `spaces-roles.md`: non-member 404 `not_found`,
module disabled 404 `module_disabled`, missing role 403 `forbidden`. Soft-deleted expenses and settlements answer 404
and never count in balances.

Code: `api/src/Framily.Api/Modules/Expenses`. The money logic is pure static code in `ExpensesMath.cs`
(`ExpenseSplitter`, `BalanceCalculator`, `ExpenseCurrencies`) and is unit tested with seeded random loops in
`ExpensesMathTests`; the endpoints only validate, persist and call it.

## Money rules
- Amounts are integers in minor units (`bigint`), never floats or decimals, on the wire and in the database. Amount is
  1 to 1,000,000,000 minor units (check constraint `> 0` in the database as well).
- Currencies and exponents: EUR, USD, GBP, CHF, SEK, NOK, DKK, PLN, CZK, CAD, AUD have exponent 2, JPY has exponent 0.
  Anything else answers 400 `unsupported_currency` (field `currency`). Input is trimmed and upper-cased. Every expense
  and settlement has one currency and there is no conversion: balances are computed per currency.
- `date` is `YYYY-MM-DD` (strict), from 2000-01-01 up to one day after today (UTC). Settlement `date` defaults to today.
- Description 1 to 120 characters after trimming (UTF-16 units). Settlement `note` at most 200 (blank becomes null).
- Shares always add up exactly to the total. The server computes the rows; the web app previews with the same algorithm.

### Split algorithms
Participants are always ordered by `userId` as lowercase GUID text, ordinal comparison (not `Guid.CompareTo`).

| Type | Input per participant | Rule |
|---|---|---|
| `Equal` | `userId` | `base = floor(total / n)`, `r = total - base * n`; the first `r` participants (by user id) get `base + 1` |
| `Percentage` | `userId`, `percentBasisPoints` 1..10000 | must sum to 10000 (else `percentages_must_sum_to_100`). `share = floor(total * bp / 10000)`; leftover cents go one each to the largest remainders `(total * bp) % 10000`, ties by user id |
| `Exact` | `userId`, `amountMinor` >= 0 | must sum to the total (else `amounts_must_sum_to_total`) |

Worked example, 100 cents split 33.33 % / 33.33 % / 33.34 % between users a < b < c (basis points 3333, 3333, 3334):
exact shares are 33.33, 33.33, 33.34; floors are 33, 33, 33 (sum 99, one leftover cent); remainders `(100 * bp) % 10000`
are 3300, 3300, 3400, so the cent goes to c: 33, 33, 34. With 10 cents: floors 3, 3, 3, remainders 3330, 3330, 3340,
so c gets it: 3, 3, 4. With 100 cents equally between a, b, c: base 33, r 1, so a gets 34 and b, c get 33.

Validation order: field checks (400 `validation_failed` with `errors{field:[message]}`), then the contract codes
(`unsupported_currency`, `invalid_participant`, `percentages_must_sum_to_100`, `amounts_must_sum_to_total`), then
membership of the payer and all participants against the space's current members (`invalid_participant`, fields
`paidByUserId` or `split.participants`; duplicates and an empty participant list use the same code). Every 400 is
`application/problem+json` with a `code` extension.

### Balances and settle-up
Per currency and user: `net = paid - own shares + settlements sent (from) - settlements received (to)`. Positive means
the user is owed money. Nets of one currency always sum to 0. They are computed with four grouped SQL aggregates
(expenses paid, shares, settlements sent, settlements received), no per-row queries.

`GET /balances` lists only currencies with activity (a non-deleted expense or settlement), alphabetically. Within a
currency rows are ordered by `netMinor` ascending (debtors first), ties by user id, and contain every current member
(0 when settled) plus former members and the anonymised bucket only while their net is non-zero. `me` has one entry per
listed currency.

Settle-up is greedy: repeatedly take the largest debtor and the largest creditor (ties by user id), transfer
`min(debt, credit)`. Each step clears at least one person, so there are at most `members - 1` transfers, and applying
all of them brings every net to exactly 0.

Worked example (EUR): Alice pays dinner 100.00 split equally between Alice, Bob and Carol (Alice's 33.34, Bob 33.33,
Carol 33.33), Bob pays a taxi 30.00 split equally (10.00 each), Carol pays Alice 10.00. Nets: Alice
`100.00 - 33.34 - 10.00 - 10.00 = 46.66`, Bob `30.00 - 33.33 - 10.00 = -13.33`, Carol `-33.33 - 10.00 + 10.00 = -33.33`.
Suggestions: Carol pays Alice 33.33, then Bob pays Alice 13.33.

## Permissions
| Action | Creator | Admin / Owner | Other member | Non-member |
|---|---|---|---|---|
| Add expense (payer and participants must be current members) | yes | yes | yes | 404 |
| Read expenses, balances, settlements | yes | yes | yes | 404 |
| Edit or delete an expense | yes | yes | 403 | 404 |
| Record a settlement | only if they are `from` or `to` | any two members | only if they are `from` or `to`, else 403 | 404 |
| Delete a settlement | yes (creator) | yes | 403 | 404 |

`canManage` is true for the creator and for Admin/Owner. `PUT` is a full replacement (shares are recomputed and
replaced in one transaction) and sets `updatedAt`. Concurrent edits of one expense answer 409 `conflict` for the loser.
Because participants and payer must be current members, an expense that involves a former member can only be edited
after removing that person from it (their old shares then disappear and their balance is re-derived).

Lists use keyset pagination ordered by `date` desc, `createdAt` desc, `id` desc (expenses and settlements alike);
`limit` default 20, max 50 (values outside are clamped); a malformed `cursor` answers 400.

Audit actions (with `SpaceId`): `expense.created`, `expense.updated`, `expense.deleted`, `settlement.created`,
`settlement.deleted`.

## Former members and account deletion
- Removing a member or a member leaving changes nothing in the ledger. Their expenses, shares and settlements stay, the
  balances keep counting them and they are marked `isFormerMember: true` (their display name is still shown). Settle-up
  suggestions can include them; payments to or from a former member cannot be recorded (settlement parties must be
  current members), so such a balance can only be closed by deleting or editing the expenses involved.
- Account deletion cannot make rows vanish (that would corrupt other people's balances), so every user reference
  (`createdById`, `paidById`, share `userId`, settlement `fromUserId`, `toUserId`, `createdById`) is set to null
  (`IPersonalDataSource` and `ON DELETE SET NULL` as a safety net). Authors then read `{userId: null, displayName:
  "Former member", hasAvatar: false, isFormerMember: true}`. All anonymised users share one "Former member" bucket
  in the balances; it never appears in settle-up suggestions because nobody can pay it. Other members' balances do not
  change.
- Texts the user typed (expense descriptions, settlement notes) stay, because they are part of the shared ledger and can
  contain other members' context. Mention this in privacy notes: deleting an account anonymises, not erases, the money
  records of a space.
- The export (`GET /api/accounts/me/export`, key `Expenses`) lists the user's own expenses (created or paid, with
  `paidByMe` and `createdByMe`), their shares, and settlements they were part of.

## Notifications
In-app only (not emailed), written through `INotifier`; a failure is logged and never fails the request.

| Type | Payload | Sent to |
|---|---|---|
| `expense.added` | `{expenseId, description, amountMinor, currency, spaceName, addedBy}` | participants (share holders) other than the creator, on create only |
| `settlement.recorded` | `{settlementId, amountMinor, currency, spaceName, fromName, toName}` | the other party of the settlement; when an admin records it for two others, both parties |

## Tests
`ExpensesMathTests` (property-style, seeded `Random`, thousands of cases per rule), `ExpensesCreateTests`,
`ExpensesBalancesTests`, `ExpensesLifecycleTests` (Testcontainers PostgreSQL), plus the route registry rules and the
input-validation sweeps in `RouteSecurityTests` and `InputValidationTests`.
