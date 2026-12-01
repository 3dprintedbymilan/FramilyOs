import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'

/*
 * Stateful fake of the Quotes API (search, favorites, random, keyset-style paging). Search is a plain
 * substring match on lower-cased text, so a literal % or _ never acts as a wildcard, like the contract says.
 */

export const quotesNow = Date.parse('2026-07-15T10:00:00Z')
export const formerQuoteUser = 'f0f0f0f0-0000-0000-0000-000000000008'

export interface StoredQuote {
  id: string
  text: string
  attributedToName: string | null
  attributedToUserId: string | null
  saidOn: string | null
  context: string | null
  createdBy: string
  createdAt: string
  updatedAt: string | null
  favorites: Set<string>
}

export interface QuotesCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface QuotesMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  now: number
  members: Map<string, string>
  quotes: StoredQuote[]
  calls: QuotesCall[]
  /** quote ids handed out by /random in order; falls back to the first quote */
  randomQueue: string[]
  failNextFavorite: number
  failNextList: number
  failNextRandom: number
  forceError: { match: RegExp, status: number, code?: string, errors?: Record<string, string[]> } | null
}

let counter = 0

export function newQuotesMock(myRole: QuotesMock['myRole'] = 'Member', spaceId = 's1'): QuotesMock {
  return {
    spaceId,
    myRole,
    now: quotesNow,
    members: new Map([[jamie.userId, 'Jamie'], [alex.userId, 'Alex'], [sam.userId, 'Sam']]),
    quotes: [],
    calls: [],
    randomQueue: [],
    failNextFavorite: 0,
    failNextList: 0,
    failNextRandom: 0,
    forceError: null,
  }
}

export interface SeedQuote {
  id?: string
  text?: string
  attributedToName?: string | null
  attributedToUserId?: string | null
  saidOn?: string | null
  context?: string | null
  createdBy?: string
  createdAt?: string
  favoritedBy?: string[]
}

export function seedQuote(mock: QuotesMock, input: SeedQuote = {}): StoredQuote {
  counter += 1
  const quote: StoredQuote = {
    id: input.id ?? `quote-${counter}`,
    text: input.text ?? `Quote number ${counter}`,
    attributedToName: input.attributedToName ?? null,
    attributedToUserId: input.attributedToUserId ?? null,
    saidOn: input.saidOn === undefined ? null : input.saidOn,
    context: input.context ?? null,
    createdBy: input.createdBy ?? alex.userId,
    createdAt: input.createdAt ?? new Date(mock.now - 86_400_000 + counter * 1000).toISOString(),
    updatedAt: null,
    favorites: new Set(input.favoritedBy ?? []),
  }
  mock.quotes.push(quote)
  return quote
}

function author(mock: QuotesMock, userId: string) {
  const name = mock.members.get(userId)
  return name
    ? { userId, displayName: name, hasAvatar: false, isFormerMember: false }
    : { userId: null, displayName: 'Former member', hasAvatar: false, isFormerMember: true }
}

const canManage = (mock: QuotesMock, quote: StoredQuote) => quote.createdBy === profile.id || mock.myRole !== 'Member'

export function quoteView(mock: QuotesMock, quote: StoredQuote) {
  return {
    id: quote.id,
    spaceId: mock.spaceId,
    text: quote.text,
    attributedToName: quote.attributedToUserId ? null : quote.attributedToName,
    attributedTo: quote.attributedToUserId ? author(mock, quote.attributedToUserId) : null,
    saidOn: quote.saidOn,
    context: quote.context,
    favoriteCount: quote.favorites.size,
    favoritedByMe: quote.favorites.has(profile.id),
    createdBy: author(mock, quote.createdBy),
    createdAt: quote.createdAt,
    updatedAt: quote.updatedAt,
    canManage: canManage(mock, quote),
  }
}

type Body = Record<string, any>

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function validate(mock: QuotesMock, body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const text = String(body.text ?? '').trim()
  if (!text || text.length > 500) errors.text = ['The quote must be 1 to 500 characters.']
  if (body.attributedToName !== undefined && body.attributedToName !== null && (String(body.attributedToName).trim().length < 1 || String(body.attributedToName).length > 60)) errors.attributedToName = ['The name must be 1 to 60 characters.']
  if (body.attributedToUserId && !mock.members.has(body.attributedToUserId)) errors.attributedToUserId = ['That person is not a member.']
  if (body.saidOn !== undefined && body.saidOn !== null) {
    const latest = new Date(mock.now + 86_400_000).toISOString().slice(0, 10)
    if (!/^\d{4}-\d{2}-\d{2}$/.test(body.saidOn) || body.saidOn < '1900-01-01' || body.saidOn > latest) errors.saidOn = ['The date is out of range.']
  }
  if (body.context && String(body.context).length > 300) errors.context = ['The context is too long.']
  return Object.keys(errors).length ? errors : null
}

function order(a: StoredQuote, b: StoredQuote): number {
  if (a.saidOn !== b.saidOn) {
    if (a.saidOn === null) return 1
    if (b.saidOn === null) return -1
    return a.saidOn < b.saidOn ? 1 : -1
  }
  if (a.createdAt !== b.createdAt) return a.createdAt < b.createdAt ? 1 : -1
  return a.id < b.id ? -1 : 1
}

export async function mockQuotesApi(page: Page, mock: QuotesMock): Promise<QuotesMock> {
  await page.route(/\/api\/spaces\/[^/]+\/quotes(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , quoteId, sub] = parts
    const body: Body | undefined = request.postData() ? request.postDataJSON() : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) {
      return problem(route, mock.forceError.status, mock.forceError.code, mock.forceError.errors)
    }

    if (quoteId === 'random') {
      if (mock.failNextRandom > 0) {
        mock.failNextRandom -= 1
        return problem(route, 500)
      }
      if (!mock.quotes.length) return route.fulfill({ status: 204 })
      const wantedId = mock.randomQueue.shift()
      const pick = mock.quotes.find((quote) => quote.id === wantedId) ?? mock.quotes[0]!
      return route.fulfill({ json: quoteView(mock, pick) })
    }

    if (!quoteId) {
      if (method === 'GET') {
        if (mock.failNextList > 0) {
          mock.failNextList -= 1
          return problem(route, 500)
        }
        const search = url.searchParams.get('search')
        if (search !== null && search.trim().length < 2) return problem(route, 400, 'validation_failed', { search: ['Type at least 2 characters.'] })
        const who = url.searchParams.get('attributedTo')
        const onlyFavorites = url.searchParams.get('favorites') === 'true'
        const needle = search?.trim().toLowerCase()
        const wanted = mock.quotes.filter((quote) => {
          if (needle) {
            const haystack = [quote.text, quote.context ?? '', quote.attributedToName ?? '', quote.attributedToUserId ? (mock.members.get(quote.attributedToUserId) ?? '') : ''].join('\n').toLowerCase()
            if (!haystack.includes(needle)) return false
          }
          if (who && quote.attributedToUserId !== who) return false
          if (onlyFavorites && !quote.favorites.has(profile.id)) return false
          return true
        }).sort(order)
        const limit = Math.min(Number(url.searchParams.get('limit') ?? 20), 50)
        const start = Number(url.searchParams.get('cursor') ?? 0)
        const items = wanted.slice(start, start + limit)
        return route.fulfill({ json: { items: items.map((quote) => quoteView(mock, quote)), nextCursor: start + limit < wanted.length ? String(start + limit) : null } })
      }
      const errors = validate(mock, body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      counter += 1
      const created = seedQuote(mock, {
        id: `quote-${counter}`,
        text: String(body!.text).trim(),
        attributedToName: body!.attributedToUserId ? null : (body!.attributedToName ? String(body!.attributedToName).trim() : null),
        attributedToUserId: body!.attributedToUserId ?? null,
        saidOn: body!.saidOn ?? null,
        context: body!.context ? String(body!.context).trim() : null,
        createdBy: profile.id,
        createdAt: new Date(mock.now + counter * 1000).toISOString(),
      })
      return route.fulfill({ status: 201, json: quoteView(mock, created) })
    }

    const quote = mock.quotes.find((item) => item.id === quoteId)
    if (!quote) return problem(route, 404, 'not_found')

    if (sub === 'favorite') {
      if (mock.failNextFavorite > 0) {
        mock.failNextFavorite -= 1
        return problem(route, 500)
      }
      if (method === 'PUT') quote.favorites.add(profile.id)
      else quote.favorites.delete(profile.id)
      return route.fulfill({ status: 204 })
    }

    if (method === 'GET') return route.fulfill({ json: quoteView(mock, quote) })
    if (!canManage(mock, quote)) return problem(route, 403, 'forbidden')
    if (method === 'DELETE') {
      mock.quotes = mock.quotes.filter((item) => item !== quote)
      return route.fulfill({ status: 204 })
    }
    const errors = validate(mock, body!)
    if (errors) return problem(route, 400, 'validation_failed', errors)
    quote.text = String(body!.text).trim()
    quote.attributedToUserId = body!.attributedToUserId ?? null
    quote.attributedToName = body!.attributedToUserId ? null : (body!.attributedToName ? String(body!.attributedToName).trim() : null)
    quote.saidOn = body!.saidOn ?? null
    quote.context = body!.context ? String(body!.context).trim() : null
    quote.updatedAt = new Date(mock.now).toISOString()
    return route.fulfill({ json: quoteView(mock, quote) })
  })
  return mock
}
