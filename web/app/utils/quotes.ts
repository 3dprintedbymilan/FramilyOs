import type { ExpenseAuthor } from './expenses'
import { addDays, localTimeZone, todayKey } from './events'

export type QuoteAuthor = ExpenseAuthor

export const minSearchLength = 2
export const maxQuoteText = 500
export const maxQuoteName = 60
export const maxQuoteContext = 300
export const searchDebounceMs = 300

export interface Quote {
  id: string
  spaceId: string
  text: string
  attributedToName: string | null
  attributedTo: QuoteAuthor | null
  saidOn: string | null
  context: string | null
  favoriteCount: number
  favoritedByMe: boolean
  createdBy: QuoteAuthor
  createdAt: string
  updatedAt: string | null
  canManage: boolean
}

export interface QuoteBody {
  text: string
  attributedToName?: string
  attributedToUserId?: string
  saidOn?: string
  context?: string
}

/** A YYYY-MM-DD string that is a real calendar day (no February 30th). */
export function isRealDay(value: string): boolean {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  if (!match) return false
  const [year, month, day] = [Number(match[1]), Number(match[2]), Number(match[3])]
  const date = new Date(Date.UTC(year, month - 1, day))
  return date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day
}

/* ---------- search ---------- */

export type SearchStatus = 'empty' | 'short' | 'ready'

export function normalizeSearch(raw: string): string {
  return raw.trim().replace(/\s+/g, ' ')
}

export function searchStatus(raw: string): SearchStatus {
  const term = normalizeSearch(raw)
  if (!term) return 'empty'
  return Array.from(term).length < minSearchLength ? 'short' : 'ready'
}

/** The search term to send, or null when nothing (or too little) was typed. */
export function effectiveSearch(raw: string): string | null {
  return searchStatus(raw) === 'ready' ? normalizeSearch(raw) : null
}

export interface QuoteFilters {
  search: string
  attributedTo: string
  favorites: boolean
}

export function quotesQuery(filters: QuoteFilters, cursor?: string | null, limit?: number): string {
  const params = new URLSearchParams()
  const search = effectiveSearch(filters.search)
  if (search) params.set('search', search)
  if (filters.attributedTo) params.set('attributedTo', filters.attributedTo)
  if (filters.favorites) params.set('favorites', 'true')
  if (cursor) params.set('cursor', cursor)
  if (limit) params.set('limit', String(limit))
  const text = params.toString()
  return text ? `?${text}` : ''
}

export function hasActiveFilters(filters: QuoteFilters): boolean {
  return !!effectiveSearch(filters.search) || !!filters.attributedTo || filters.favorites
}

/* ---------- display ---------- */

/** Who said it: a member (wins), a free-text name, a former member, or nobody. */
export function attributionOf(quote: Pick<Quote, 'attributedTo' | 'attributedToName'>, formerLabel: string): string | null {
  if (quote.attributedTo) {
    return quote.attributedTo.userId && quote.attributedTo.displayName ? quote.attributedTo.displayName : formerLabel
  }
  return quote.attributedToName?.trim() || null
}

export function applyFavorite(quote: Quote, on: boolean): Quote {
  if (quote.favoritedByMe === on) return quote
  return { ...quote, favoritedByMe: on, favoriteCount: Math.max(0, quote.favoriteCount + (on ? 1 : -1)) }
}

/* ---------- form ---------- */

export const otherAttribution = '__other__'

export interface QuoteFormState {
  text: string
  /** '' = nobody, otherAttribution = free text, otherwise a member user id */
  attribution: string
  name: string
  saidOn: string
  context: string
}

export type QuoteField = 'text' | 'attribution' | 'name' | 'saidOn' | 'context'
export type QuoteFormErrors = Partial<Record<QuoteField, string>>

export function defaultQuoteForm(): QuoteFormState {
  return { text: '', attribution: '', name: '', saidOn: '', context: '' }
}

export function quoteToForm(quote: Quote, memberIds: readonly string[]): QuoteFormState {
  const userId = quote.attributedTo?.userId ?? null
  let attribution = ''
  let name = ''
  if (userId && memberIds.includes(userId)) attribution = userId
  else if (quote.attributedToName) {
    attribution = otherAttribution
    name = quote.attributedToName
  }
  else if (quote.attributedTo) {
    attribution = otherAttribution
    name = quote.attributedTo.userId ? quote.attributedTo.displayName : ''
  }
  return { text: quote.text, attribution, name, saidOn: quote.saidOn ?? '', context: quote.context ?? '' }
}

export function validateQuoteForm(form: QuoteFormState, now: Date = new Date(), timeZone: string = localTimeZone()): QuoteFormErrors {
  const errors: QuoteFormErrors = {}
  const text = form.text.trim()
  if (!text) errors.text = 'quotes.form.validation.textRequired'
  else if (text.length > maxQuoteText) errors.text = 'quotes.form.validation.textTooLong'
  if (form.attribution === otherAttribution) {
    const name = form.name.trim()
    if (!name) errors.name = 'quotes.form.validation.nameRequired'
    else if (name.length > maxQuoteName) errors.name = 'quotes.form.validation.nameTooLong'
  }
  if (form.saidOn) {
    if (!isRealDay(form.saidOn)) errors.saidOn = 'quotes.form.validation.dateInvalid'
    else if (form.saidOn < '1900-01-01') errors.saidOn = 'quotes.form.validation.dateTooOld'
    else if (form.saidOn > addDays(todayKey(now, timeZone), 1)) errors.saidOn = 'quotes.form.validation.dateFuture'
  }
  if (form.context.trim().length > maxQuoteContext) errors.context = 'quotes.form.validation.contextTooLong'
  return errors
}

export function buildQuoteBody(form: QuoteFormState): QuoteBody {
  const body: QuoteBody = { text: form.text.trim() }
  if (form.attribution === otherAttribution) {
    const name = form.name.trim()
    if (name) body.attributedToName = name
  }
  else if (form.attribution) {
    body.attributedToUserId = form.attribution
  }
  if (form.saidOn) body.saidOn = form.saidOn
  const context = form.context.trim()
  if (context) body.context = context
  return body
}

export function serverFieldToQuoteField(field: string): QuoteField | null {
  switch (field.toLowerCase()) {
    case 'text': return 'text'
    case 'attributedtoname': return 'name'
    case 'attributedtouserid': return 'attribution'
    case 'saidon': return 'saidOn'
    case 'context': return 'context'
    default: return null
  }
}

const errorKeys: Record<string, string> = {
  invalid_member: 'quotes.errors.invalidMember',
}

export function quoteErrorKey(error: { status: number, code?: string }, fallback = 'quotes.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'quotes.errors.forbidden'
  if (error.status === 404) return 'quotes.errors.notFound'
  return fallback
}
