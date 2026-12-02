import type { ExpenseAuthor } from './expenses'
import { formatAmountInput, formatMoney, parseAmount } from './money'

export const listKinds = ['Checklist', 'BucketList', 'Wishlist', 'Shopping', 'Packing', 'Custom'] as const
export type ListKind = (typeof listKinds)[number]

export const maxListTitle = 80
export const maxListDescription = 300
export const maxItemText = 200
export const maxItemNote = 500
export const maxItemUrl = 500
export const maxItemsPerList = 500

export type ListAuthor = ExpenseAuthor

export interface ListSummary {
  id: string
  spaceId: string
  title: string
  description: string | null
  kind: ListKind
  itemCount: number
  doneCount: number
  /** true when the viewer is the owner of this wishlist: reservations are hidden from them */
  ownerOnlyView: boolean
  wishlistOwner?: ListAuthor | null
  currency?: string | null
  createdBy: ListAuthor
  createdAt: string
  updatedAt: string
  archivedAt: string | null
  canManage: boolean
}

export interface ListItem {
  id: string
  listId: string
  text: string
  note: string | null
  url: string | null
  priceCents: number | null
  currency: string | null
  done: boolean
  doneAt: string | null
  doneBy: ListAuthor | null
  position: number
  assignee: ListAuthor | null
  dueDate: string | null
  reservedBy: ListAuthor | null
  reservedByMe: boolean
  createdBy: ListAuthor
  createdAt: string
  canManage: boolean
}

export interface ListDetail extends ListSummary {
  items: ListItem[]
}

export interface ListBody {
  title: string
  description: string | null
  kind: ListKind
  wishlistOwnerUserId?: string
}

export interface ItemBody {
  text: string
  note: string | null
  url: string | null
  priceCents: number | null
  currency: string | null
  assigneeUserId: string | null
  dueDate: string | null
}

export const isWishlist = (kind: ListKind) => kind === 'Wishlist'

export function normalizeKind(value: unknown): ListKind | null {
  return (listKinds as readonly string[]).includes(String(value)) ? (value as ListKind) : null
}

/* ---------- progress ---------- */

export function progressPercent(done: number, total: number): number {
  if (total <= 0) return 0
  return Math.max(0, Math.min(100, Math.round((done / total) * 100)))
}

/* ---------- grouping ---------- */

export function groupByKind<T extends { kind: ListKind }>(lists: readonly T[]): { kind: ListKind, lists: T[] }[] {
  const groups: { kind: ListKind, lists: T[] }[] = []
  for (const kind of listKinds) {
    const matching = lists.filter((list) => list.kind === kind)
    if (matching.length) groups.push({ kind, lists: matching })
  }
  return groups
}

export function splitItems(items: readonly ListItem[]): { open: ListItem[], done: ListItem[] } {
  const ordered = [...items].sort((a, b) => a.position - b.position)
  return { open: ordered.filter((item) => !item.done), done: ordered.filter((item) => item.done) }
}

/** Completed items, newest completion first (bucket list "done on" section). */
export function sortCompleted(items: readonly ListItem[]): ListItem[] {
  return [...items].sort((a, b) => (b.doneAt ?? '').localeCompare(a.doneAt ?? '') || a.position - b.position)
}

/* ---------- reorder ---------- */

export function swapIds(allIds: readonly string[], a: string, b: string): string[] | null {
  const from = allIds.indexOf(a)
  const to = allIds.indexOf(b)
  if (from < 0 || to < 0) return null
  const next = [...allIds]
  next[from] = b
  next[to] = a
  return next
}

/** Moves `id` one step up or down among `visibleIds`, returning the full new order of `allIds` (or null when impossible). */
export function moveWithin(allIds: readonly string[], visibleIds: readonly string[], id: string, direction: -1 | 1): string[] | null {
  const at = visibleIds.indexOf(id)
  const target = visibleIds[at + direction]
  if (at < 0 || target === undefined) return null
  return swapIds(allIds, id, target)
}

/** Moves `id` to the slot currently occupied by `targetId` (drag and drop). */
export function moveBefore(allIds: readonly string[], id: string, targetId: string): string[] | null {
  if (id === targetId || !allIds.includes(id) || !allIds.includes(targetId)) return null
  const forward = allIds.indexOf(id) < allIds.indexOf(targetId)
  const without = allIds.filter((value) => value !== id)
  const to = without.indexOf(targetId)
  without.splice(forward ? to + 1 : to, 0, id)
  return without
}

export function applyOrder(items: readonly ListItem[], order: readonly string[]): ListItem[] {
  const byId = new Map(items.map((item) => [item.id, item]))
  return order.flatMap((id, position) => {
    const item = byId.get(id)
    return item ? [{ ...item, position }] : []
  })
}

/* ---------- counts ---------- */

export function recount<T extends ListSummary>(list: T, items: readonly ListItem[]): T {
  return { ...list, itemCount: items.length, doneCount: items.filter((item) => item.done).length }
}

/* ---------- links ---------- */

export function safeHttpsUrl(value: string | null | undefined): string | null {
  if (!value) return null
  try {
    const parsed = new URL(value)
    return parsed.protocol === 'https:' ? parsed.toString() : null
  }
  catch {
    return null
  }
}

export function hostOf(value: string): string {
  try {
    return new URL(value).hostname.replace(/^www\./, '')
  }
  catch {
    return value
  }
}

/* ---------- wishlist reservation states ---------- */

export type ReservationState = 'hidden' | 'free' | 'mine' | 'other'

export function reservationState(list: Pick<ListSummary, 'kind' | 'ownerOnlyView'>, item: Pick<ListItem, 'reservedBy' | 'reservedByMe'>): ReservationState {
  if (!isWishlist(list.kind) || list.ownerOnlyView) return 'hidden'
  if (item.reservedByMe) return 'mine'
  return item.reservedBy ? 'other' : 'free'
}

/* ---------- forms ---------- */

export interface ListFormState {
  title: string
  description: string
  kind: ListKind
  wishlistOwnerUserId: string
}

export type ListFormErrors = Partial<Record<'title' | 'description', string>>

export function defaultListForm(kind: ListKind = 'Checklist', ownerUserId = ''): ListFormState {
  return { title: '', description: '', kind, wishlistOwnerUserId: ownerUserId }
}

const chars = (value: string) => Array.from(value).length

export function validateListForm(form: ListFormState): ListFormErrors {
  const errors: ListFormErrors = {}
  const title = form.title.trim()
  if (!title) errors.title = 'lists.form.validation.titleRequired'
  else if (chars(title) > maxListTitle) errors.title = 'lists.form.validation.titleTooLong'
  if (chars(form.description.trim()) > maxListDescription) errors.description = 'lists.form.validation.descriptionTooLong'
  return errors
}

export function buildListBody(form: ListFormState): ListBody {
  const description = form.description.trim()
  return {
    title: form.title.trim(),
    description: description || null,
    kind: form.kind,
    ...(isWishlist(form.kind) && form.wishlistOwnerUserId ? { wishlistOwnerUserId: form.wishlistOwnerUserId } : {}),
  }
}

export interface ItemFormState {
  text: string
  note: string
  url: string
  price: string
  assigneeUserId: string
  dueDate: string
}

export type ItemFormErrors = Partial<Record<'text' | 'note' | 'url' | 'price' | 'dueDate', string>>

export function emptyItemForm(): ItemFormState {
  return { text: '', note: '', url: '', price: '', assigneeUserId: '', dueDate: '' }
}

export function itemToForm(item: ListItem, locale: string, fallbackCurrency = 'EUR'): ItemFormState {
  const currency = item.currency ?? fallbackCurrency
  return {
    text: item.text,
    note: item.note ?? '',
    url: item.url ?? '',
    price: item.priceCents === null ? '' : formatAmountInput(item.priceCents, currency, locale),
    assigneeUserId: item.assignee?.userId ?? '',
    dueDate: item.dueDate ?? '',
  }
}

export function isDateKey(value: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false
  const ms = Date.parse(`${value}T00:00:00Z`)
  return !Number.isNaN(ms) && new Date(ms).toISOString().slice(0, 10) === value
}

export function validateItemForm(form: ItemFormState, locale: string, currency: string, wishlist: boolean): ItemFormErrors {
  const errors: ItemFormErrors = {}
  const text = form.text.trim()
  if (!text) errors.text = 'lists.item.validation.textRequired'
  else if (chars(text) > maxItemText) errors.text = 'lists.item.validation.textTooLong'
  if (chars(form.note.trim()) > maxItemNote) errors.note = 'lists.item.validation.noteTooLong'
  const url = form.url.trim()
  if (url) {
    if (chars(url) > maxItemUrl) errors.url = 'lists.item.validation.urlTooLong'
    else if (!safeHttpsUrl(url)) errors.url = 'lists.item.validation.urlInvalid'
  }
  if (wishlist && form.price.trim() && parseAmount(form.price.trim(), locale, currency) === null) errors.price = 'lists.item.validation.priceInvalid'
  if (form.dueDate && !isDateKey(form.dueDate)) errors.dueDate = 'lists.item.validation.dueInvalid'
  return errors
}

export function buildItemBody(form: ItemFormState, locale: string, currency: string, wishlist: boolean): ItemBody {
  const note = form.note.trim()
  const url = form.url.trim()
  const priceText = form.price.trim()
  const price = wishlist && priceText ? parseAmount(priceText, locale, currency) : null
  return {
    text: form.text.trim(),
    note: note || null,
    url: url || null,
    priceCents: price,
    currency: price === null ? null : currency,
    assigneeUserId: form.assigneeUserId || null,
    dueDate: form.dueDate || null,
  }
}

export function mapItemServerFields(fields: Record<string, string>): ItemFormErrors {
  const mapped: ItemFormErrors = {}
  const aliases: Record<string, keyof ItemFormErrors> = { text: 'text', note: 'note', url: 'url', priceCents: 'price', currency: 'price', dueDate: 'dueDate' }
  for (const [name, message] of Object.entries(fields)) {
    const slot = aliases[name]
    if (slot) mapped[slot] ??= message
  }
  return mapped
}

export function mapListServerFields(fields: Record<string, string>): ListFormErrors {
  const mapped: ListFormErrors = {}
  if (fields.title) mapped.title = fields.title
  if (fields.description) mapped.description = fields.description
  return mapped
}

export function hasErrors(errors: object): boolean {
  return Object.keys(errors).length > 0
}

/* ---------- errors ---------- */

const errorKeys: Record<string, string> = {
  limit_reached: 'lists.errors.limitReached',
  already_reserved: 'lists.errors.alreadyReserved',
  list_archived: 'lists.errors.listArchived',
}

export function listErrorKey(error: { status: number, code?: string }, fallback = 'lists.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'lists.errors.forbidden'
  if (error.status === 404) return 'lists.errors.notFound'
  return fallback
}

export function itemPriceText(item: Pick<ListItem, 'priceCents' | 'currency'>, locale: string, fallbackCurrency = 'EUR'): string {
  if (item.priceCents === null) return ''
  return formatMoney(item.priceCents, item.currency ?? fallbackCurrency, locale)
}
