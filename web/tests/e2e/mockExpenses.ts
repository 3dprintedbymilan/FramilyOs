import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'

/*
 * Stateful fake of the Expenses API. The allocation and balance code below is deliberately written
 * differently from app/utils/money.ts (BigInt arithmetic, scan based) so the tests catch drift between
 * the web preview and the contract.
 */

export const fixedNow = Date.parse('2026-07-15T10:00:00Z')

const supported: Record<string, number> = {
  EUR: 2, USD: 2, GBP: 2, CHF: 2, SEK: 2, NOK: 2, DKK: 2, PLN: 2, CZK: 2, CAD: 2, AUD: 2, JPY: 0,
}

export type SplitKind = 'Equal' | 'Percentage' | 'Exact'

export interface StoredShare {
  userId: string
  amountMinor: number
  percentBasisPoints: number | null
}

export interface StoredExpense {
  id: string
  description: string
  amountMinor: number
  currency: string
  date: string
  paidBy: string
  splitType: SplitKind
  shares: StoredShare[]
  createdBy: string
  createdAt: string
  updatedAt: string | null
}

export interface StoredSettlement {
  id: string
  from: string
  to: string
  amountMinor: number
  currency: string
  date: string
  note: string | null
  createdBy: string
  createdAt: string
}

export interface ExpensesCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface ExpensesMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  now: number
  /** current members of the space by id */
  members: Map<string, string>
  expenses: StoredExpense[]
  settlements: StoredSettlement[]
  calls: ExpensesCall[]
  failNextList: number
  failNextBalances: number
  failNextDelete: number
  forceExpenseError: { status: number, code?: string, errors?: Record<string, string[]> } | null
}

export const formerId = 'f0f0f0f0-0000-0000-0000-000000000001'

let counter = 0

export function newExpensesMock(myRole: ExpensesMock['myRole'] = 'Member', spaceId = 's1'): ExpensesMock {
  return {
    spaceId,
    myRole,
    now: fixedNow,
    members: new Map([[jamie.userId, 'Jamie'], [alex.userId, 'Alex'], [sam.userId, 'Sam']]),
    expenses: [],
    settlements: [],
    calls: [],
    failNextList: 0,
    failNextBalances: 0,
    failNextDelete: 0,
    forceExpenseError: null,
  }
}

// ------------------------------------------------------------ independent allocation code

function sortedIds(ids: string[]): string[] {
  return ids.map((id) => id.toLowerCase()).sort()
}

export function referenceEqual(total: number, ids: string[]): Map<string, number> {
  const order = sortedIds(ids)
  const n = BigInt(order.length)
  const big = BigInt(total)
  const result = new Map<string, number>()
  order.forEach((id, index) => {
    const extra = BigInt(index) < big % n ? 1n : 0n
    result.set(id, Number(big / n + extra))
  })
  return result
}

export function referencePercentage(total: number, entries: { userId: string, bp: number }[]): Map<string, number> {
  const order = [...entries].map((entry) => ({ userId: entry.userId.toLowerCase(), bp: BigInt(entry.bp) })).sort((a, b) => (a.userId < b.userId ? -1 : 1))
  const big = BigInt(total)
  const parts = order.map((entry) => ({ userId: entry.userId, floor: (big * entry.bp) / 10000n, frac: (big * entry.bp) % 10000n, extra: 0n }))
  let leftover = big - parts.reduce((acc, part) => acc + part.floor, 0n)
  while (leftover > 0n) {
    let best = -1
    for (let index = 0; index < parts.length; index += 1) {
      const part = parts[index]!
      if (part.extra === 1n) continue
      if (best === -1 || part.frac > parts[best]!.frac) best = index
    }
    parts[best]!.extra = 1n
    leftover -= 1n
  }
  return new Map(parts.map((part) => [part.userId, Number(part.floor + part.extra)]))
}

function computeShares(total: number, split: { type: SplitKind, participants: { userId: string, percentBasisPoints?: number, amountMinor?: number }[] }): StoredShare[] {
  const ids = split.participants.map((p) => p.userId)
  if (split.type === 'Equal') {
    const map = referenceEqual(total, ids)
    return sortedIds(ids).map((id) => ({ userId: id, amountMinor: map.get(id)!, percentBasisPoints: null }))
  }
  if (split.type === 'Percentage') {
    const map = referencePercentage(total, split.participants.map((p) => ({ userId: p.userId, bp: p.percentBasisPoints ?? 0 })))
    return sortedIds(ids).map((id) => ({
      userId: id,
      amountMinor: map.get(id)!,
      percentBasisPoints: split.participants.find((p) => p.userId.toLowerCase() === id)!.percentBasisPoints ?? 0,
    }))
  }
  return sortedIds(ids).map((id) => ({
    userId: id,
    amountMinor: split.participants.find((p) => p.userId.toLowerCase() === id)!.amountMinor ?? 0,
    percentBasisPoints: null,
  }))
}

// ------------------------------------------------------------ seeding

export interface SeedExpense {
  id?: string
  description?: string
  amountMinor?: number
  currency?: string
  date?: string
  paidBy?: string
  split?: { type: SplitKind, participants: { userId: string, percentBasisPoints?: number, amountMinor?: number }[] }
  createdBy?: string
  createdAt?: string
}

export function seedExpense(mock: ExpensesMock, input: SeedExpense = {}): StoredExpense {
  counter += 1
  const amountMinor = input.amountMinor ?? 3000
  const split = input.split ?? { type: 'Equal' as const, participants: [...mock.members.keys()].map((userId) => ({ userId })) }
  const expense: StoredExpense = {
    id: input.id ?? `expense-${counter}`,
    description: input.description ?? `Expense ${counter}`,
    amountMinor,
    currency: input.currency ?? 'EUR',
    date: input.date ?? '2026-07-10',
    paidBy: input.paidBy ?? alex.userId,
    splitType: split.type,
    shares: computeShares(amountMinor, split),
    createdBy: input.createdBy ?? alex.userId,
    createdAt: input.createdAt ?? new Date(mock.now - 86_400_000 + counter * 1000).toISOString(),
    updatedAt: null,
  }
  mock.expenses.push(expense)
  return expense
}

export function seedSettlement(mock: ExpensesMock, input: Partial<StoredSettlement> = {}): StoredSettlement {
  counter += 1
  const settlement: StoredSettlement = {
    id: input.id ?? `settlement-${counter}`,
    from: input.from ?? sam.userId,
    to: input.to ?? alex.userId,
    amountMinor: input.amountMinor ?? 1000,
    currency: input.currency ?? 'EUR',
    date: input.date ?? '2026-07-11',
    note: input.note ?? null,
    createdBy: input.createdBy ?? input.from ?? sam.userId,
    createdAt: input.createdAt ?? new Date(mock.now - 43_200_000 + counter * 1000).toISOString(),
  }
  mock.settlements.push(settlement)
  return settlement
}

// ------------------------------------------------------------ views and balances

function author(mock: ExpensesMock, userId: string) {
  const name = mock.members.get(userId)
  return name
    ? { userId, displayName: name, hasAvatar: false, isFormerMember: false }
    : { userId: null, displayName: 'Former member', hasAvatar: false, isFormerMember: true }
}

const canManage = (mock: ExpensesMock, creator: string) => creator === profile.id || mock.myRole !== 'Member'

export function expenseView(mock: ExpensesMock, expense: StoredExpense) {
  return {
    id: expense.id,
    spaceId: mock.spaceId,
    description: expense.description,
    amountMinor: expense.amountMinor,
    currency: expense.currency,
    date: expense.date,
    paidBy: author(mock, expense.paidBy),
    splitType: expense.splitType,
    shares: expense.shares.map((share) => ({ user: author(mock, share.userId), amountMinor: share.amountMinor, percentBasisPoints: share.percentBasisPoints })),
    createdBy: author(mock, expense.createdBy),
    createdAt: expense.createdAt,
    updatedAt: expense.updatedAt,
    canManage: canManage(mock, expense.createdBy),
  }
}

export function settlementView(mock: ExpensesMock, settlement: StoredSettlement) {
  return {
    id: settlement.id,
    spaceId: mock.spaceId,
    from: author(mock, settlement.from),
    to: author(mock, settlement.to),
    amountMinor: settlement.amountMinor,
    currency: settlement.currency,
    date: settlement.date,
    note: settlement.note,
    createdBy: author(mock, settlement.createdBy),
    createdAt: settlement.createdAt,
    canManage: canManage(mock, settlement.createdBy),
  }
}

export function netsByCurrency(mock: ExpensesMock): Map<string, Map<string, number>> {
  const result = new Map<string, Map<string, number>>()
  const bump = (currency: string, userId: string, delta: number) => {
    const nets = result.get(currency) ?? new Map<string, number>()
    nets.set(userId, (nets.get(userId) ?? 0) + delta)
    result.set(currency, nets)
  }
  for (const expense of mock.expenses) {
    bump(expense.currency, expense.paidBy, expense.amountMinor)
    for (const share of expense.shares) bump(expense.currency, share.userId, -share.amountMinor)
  }
  for (const settlement of mock.settlements) {
    bump(settlement.currency, settlement.from, settlement.amountMinor)
    bump(settlement.currency, settlement.to, -settlement.amountMinor)
  }
  return result
}

export function settleUp(nets: Map<string, number>): { from: string, to: string, amountMinor: number }[] {
  const debtors = [...nets].filter(([, net]) => net < 0).map(([id, net]) => ({ id, left: -net }))
  const creditors = [...nets].filter(([, net]) => net > 0).map(([id, net]) => ({ id, left: net }))
  const transfers: { from: string, to: string, amountMinor: number }[] = []
  const biggest = (list: { id: string, left: number }[]) =>
    list.filter((item) => item.left > 0).sort((a, b) => b.left - a.left || (a.id < b.id ? -1 : 1))[0]
  for (;;) {
    const debtor = biggest(debtors)
    const creditor = biggest(creditors)
    if (!debtor || !creditor) break
    const amount = Math.min(debtor.left, creditor.left)
    transfers.push({ from: debtor.id, to: creditor.id, amountMinor: amount })
    debtor.left -= amount
    creditor.left -= amount
  }
  return transfers
}

export function balancesView(mock: ExpensesMock) {
  const nets = netsByCurrency(mock)
  const currencies = [...nets.keys()].sort()
  return {
    currencies: currencies.map((currency) => {
      const map = nets.get(currency)!
      const ids = new Set<string>([...mock.members.keys(), ...[...map].filter(([id, net]) => !mock.members.has(id) && net !== 0).map(([id]) => id)])
      const rows = [...ids].map((id) => ({ id, net: map.get(id) ?? 0 })).sort((a, b) => a.net - b.net || (a.id < b.id ? -1 : 1))
      return {
        currency,
        balances: rows.map((row) => ({ user: author(mock, row.id), netMinor: row.net })),
        settleUp: settleUp(map).map((transfer) => ({ from: author(mock, transfer.from), to: author(mock, transfer.to), amountMinor: transfer.amountMinor })),
      }
    }),
    me: currencies.map((currency) => ({ currency, netMinor: nets.get(currency)!.get(profile.id) ?? 0 })),
  }
}

// ------------------------------------------------------------ validation

type Body = Record<string, any>

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  return { items: items.slice(start, start + limit), nextCursor: start + limit < items.length ? String(start + limit) : null }
}

function dateOk(mock: ExpensesMock, date: unknown): boolean {
  if (typeof date !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(date)) return false
  const latest = new Date(mock.now + 86_400_000).toISOString().slice(0, 10)
  return date >= '2000-01-01' && date <= latest
}

function validateExpense(mock: ExpensesMock, body: Body): { status: number, code?: string, errors: Record<string, string[]> } | null {
  const errors: Record<string, string[]> = {}
  const description = String(body.description ?? '').trim()
  if (!description || description.length > 120) errors.description = ['Description must be 1 to 120 characters.']
  if (!Number.isInteger(body.amountMinor) || body.amountMinor < 1 || body.amountMinor > 1_000_000_000) errors.amountMinor = ['Amount is out of range.']
  if (!dateOk(mock, body.date)) errors.date = ['Date is out of range.']
  if (!mock.members.has(String(body.paidByUserId))) errors.paidByUserId = ['The payer must be a member.']
  if (Object.keys(errors).length) return { status: 400, code: 'validation_failed', errors }
  if (!(body.currency in supported)) return { status: 400, code: 'unsupported_currency', errors: { currency: ['Unsupported currency.'] } }

  const split = body.split ?? {}
  const participants: Body[] = Array.isArray(split.participants) ? split.participants : []
  const ids = participants.map((p) => String(p.userId))
  if (!['Equal', 'Percentage', 'Exact'].includes(split.type)) return { status: 400, code: 'validation_failed', errors: { 'split.type': ['Unknown split type.'] } }
  if (!participants.length || new Set(ids).size !== ids.length || ids.some((id) => !mock.members.has(id))) {
    return { status: 400, code: 'invalid_participant', errors: { 'split.participants': ['Participants must be distinct current members.'] } }
  }
  if (split.type === 'Percentage') {
    const bps = participants.map((p) => p.percentBasisPoints)
    if (bps.some((bp) => !Number.isInteger(bp) || bp < 1 || bp > 10_000) || bps.reduce((a, b) => a + b, 0) !== 10_000) {
      return { status: 400, code: 'percentages_must_sum_to_100', errors: { 'split.participants': ['Percentages must add up to 100.'] } }
    }
  }
  if (split.type === 'Exact') {
    const amounts = participants.map((p) => p.amountMinor)
    if (amounts.some((a) => !Number.isInteger(a) || a < 0) || !amounts.some((a) => a > 0) || amounts.reduce((a, b) => a + b, 0) !== body.amountMinor) {
      return { status: 400, code: 'amounts_must_sum_to_total', errors: { 'split.participants': ['Amounts must add up to the total.'] } }
    }
  }
  return null
}

function applyBody(expense: StoredExpense, body: Body) {
  expense.description = String(body.description).trim()
  expense.amountMinor = body.amountMinor
  expense.currency = body.currency
  expense.date = body.date
  expense.paidBy = body.paidByUserId
  expense.splitType = body.split.type
  expense.shares = computeShares(body.amountMinor, body.split)
}

export async function mockExpensesApi(page: Page, mock: ExpensesMock): Promise<ExpensesMock> {
  await page.route(/\/api\/spaces\/[^/]+\/(expenses|settlements|balances)(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, resource, itemId] = parts
    const body: Body | undefined = request.postData() ? request.postDataJSON() : undefined
    mock.calls.push({ method, path: parts.slice(1).join('/'), body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    const limit = Math.min(Number(url.searchParams.get('limit') ?? 20), 50)
    const cursor = url.searchParams.get('cursor')

    if (resource === 'balances') {
      if (mock.failNextBalances > 0) {
        mock.failNextBalances -= 1
        return problem(route, 500)
      }
      return route.fulfill({ json: balancesView(mock) })
    }

    if (resource === 'expenses') {
      if (!itemId) {
        if (method === 'GET') {
          if (mock.failNextList > 0) {
            mock.failNextList -= 1
            return problem(route, 500)
          }
          const ordered = [...mock.expenses].sort((a, b) =>
            (a.date < b.date ? 1 : a.date > b.date ? -1 : 0)
            || (a.createdAt < b.createdAt ? 1 : a.createdAt > b.createdAt ? -1 : 0)
            || (a.id < b.id ? -1 : 1))
          const result = paginate(ordered, cursor, limit)
          return route.fulfill({ json: { items: result.items.map((item) => expenseView(mock, item)), nextCursor: result.nextCursor } })
        }
        if (mock.forceExpenseError) return problem(route, mock.forceExpenseError.status, mock.forceExpenseError.code, mock.forceExpenseError.errors)
        const failure = validateExpense(mock, body!)
        if (failure) return problem(route, failure.status, failure.code, failure.errors)
        counter += 1
        const created: StoredExpense = {
          id: `expense-${counter}`,
          description: '',
          amountMinor: 0,
          currency: 'EUR',
          date: '',
          paidBy: '',
          splitType: 'Equal',
          shares: [],
          createdBy: profile.id,
          createdAt: new Date(mock.now + counter * 1000).toISOString(),
          updatedAt: null,
        }
        applyBody(created, body!)
        mock.expenses.push(created)
        return route.fulfill({ status: 201, json: expenseView(mock, created) })
      }

      const expense = mock.expenses.find((item) => item.id === itemId)
      if (!expense) return problem(route, 404, 'not_found')
      if (method === 'GET') return route.fulfill({ json: expenseView(mock, expense) })
      if (!canManage(mock, expense.createdBy)) return problem(route, 403, 'forbidden')
      if (method === 'DELETE') {
        if (mock.failNextDelete > 0) {
          mock.failNextDelete -= 1
          return problem(route, 500)
        }
        mock.expenses = mock.expenses.filter((item) => item !== expense)
        return route.fulfill({ status: 204 })
      }
      if (mock.forceExpenseError) return problem(route, mock.forceExpenseError.status, mock.forceExpenseError.code, mock.forceExpenseError.errors)
      const failure = validateExpense(mock, body!)
      if (failure) return problem(route, failure.status, failure.code, failure.errors)
      applyBody(expense, body!)
      expense.updatedAt = new Date(mock.now).toISOString()
      return route.fulfill({ json: expenseView(mock, expense) })
    }

    // settlements
    if (!itemId) {
      if (method === 'GET') {
        const ordered = [...mock.settlements].sort((a, b) => (a.createdAt < b.createdAt ? 1 : a.createdAt > b.createdAt ? -1 : 0))
        const result = paginate(ordered, cursor, limit)
        return route.fulfill({ json: { items: result.items.map((item) => settlementView(mock, item)), nextCursor: result.nextCursor } })
      }
      const errors: Record<string, string[]> = {}
      const b = body!
      if (!Number.isInteger(b.amountMinor) || b.amountMinor < 1 || b.amountMinor > 1_000_000_000) errors.amountMinor = ['Amount is out of range.']
      if (b.note && String(b.note).length > 200) errors.note = ['Note is too long.']
      if (b.fromUserId === b.toUserId) errors.toUserId = ['From and to must differ.']
      if (b.date !== undefined && !dateOk(mock, b.date)) errors.date = ['Date is out of range.']
      if (Object.keys(errors).length) return problem(route, 400, 'validation_failed', errors)
      if (!(b.currency in supported)) return problem(route, 400, 'unsupported_currency', { currency: ['Unsupported currency.'] })
      if (!mock.members.has(b.fromUserId) || !mock.members.has(b.toUserId)) return problem(route, 400, 'invalid_participant', { toUserId: ['Both people must be current members.'] })
      if (mock.myRole === 'Member' && b.fromUserId !== profile.id && b.toUserId !== profile.id) return problem(route, 403, 'forbidden')
      counter += 1
      const created: StoredSettlement = {
        id: `settlement-${counter}`,
        from: b.fromUserId,
        to: b.toUserId,
        amountMinor: b.amountMinor,
        currency: b.currency,
        date: b.date ?? new Date(mock.now).toISOString().slice(0, 10),
        note: b.note ?? null,
        createdBy: profile.id,
        createdAt: new Date(mock.now + counter * 1000).toISOString(),
      }
      mock.settlements.push(created)
      return route.fulfill({ status: 201, json: settlementView(mock, created) })
    }
    const settlement = mock.settlements.find((item) => item.id === itemId)
    if (!settlement) return problem(route, 404, 'not_found')
    if (!canManage(mock, settlement.createdBy)) return problem(route, 403, 'forbidden')
    mock.settlements = mock.settlements.filter((item) => item !== settlement)
    return route.fulfill({ status: 204 })
  })

  return mock
}
