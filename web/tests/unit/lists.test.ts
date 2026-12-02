import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  applyOrder, buildItemBody, buildListBody, defaultListForm, emptyItemForm, groupByKind, hostOf, itemPriceText, listErrorKey,
  moveBefore, moveWithin, progressPercent, recount, reservationState, safeHttpsUrl, sortCompleted, splitItems, validateItemForm, validateListForm,
} from '../../app/utils/lists'
import type { ListItem, ListSummary } from '../../app/utils/lists'
import { calendarItemLink, calendarIconPaths, defaultFilters, applyFilters } from '../../app/utils/calendar'
import type { CalendarItem } from '../../app/utils/calendar'

const author = { userId: 'u1', displayName: 'Alex', hasAvatar: false, isFormerMember: false }

function item(id: string, position: number, extra: Partial<ListItem> = {}): ListItem {
  return {
    id, listId: 'l1', text: id, note: null, url: null, priceCents: null, currency: null, done: false, doneAt: null, doneBy: null, position,
    assignee: null, dueDate: null, reservedBy: null, reservedByMe: false, createdBy: author, createdAt: '2026-07-01T00:00:00Z', canManage: true, ...extra,
  }
}

function summary(extra: Partial<ListSummary> = {}): ListSummary {
  return {
    id: 'l1', spaceId: 's1', title: 'Trip', description: null, kind: 'Checklist', itemCount: 0, doneCount: 0, ownerOnlyView: false,
    createdBy: author, createdAt: '2026-07-01T00:00:00Z', updatedAt: '2026-07-01T00:00:00Z', archivedAt: null, canManage: true, ...extra,
  }
}

describe('progress and grouping', () => {
  it('computes a clamped percentage', () => {
    expect(progressPercent(0, 0)).toBe(0)
    expect(progressPercent(1, 3)).toBe(33)
    expect(progressPercent(5, 3)).toBe(100)
  })

  it('groups lists by kind in the fixed kind order and skips empty kinds', () => {
    const groups = groupByKind([summary({ id: 'a', kind: 'Wishlist' }), summary({ id: 'b', kind: 'Checklist' }), summary({ id: 'c', kind: 'Wishlist' })])
    expect(groups.map((group) => [group.kind, group.lists.map((list) => list.id)])).toEqual([['Checklist', ['b']], ['Wishlist', ['a', 'c']]])
  })

  it('splits open and done items by position and sorts completed by newest completion', () => {
    const items = [item('c', 2), item('a', 0, { done: true, doneAt: '2026-07-02T00:00:00Z' }), item('b', 1, { done: true, doneAt: '2026-07-05T00:00:00Z' })]
    const { open, done } = splitItems(items)
    expect(open.map((entry) => entry.id)).toEqual(['c'])
    expect(sortCompleted(done).map((entry) => entry.id)).toEqual(['b', 'a'])
  })

  it('recounts items and done items', () => {
    expect(recount(summary(), [item('a', 0), item('b', 1, { done: true })])).toMatchObject({ itemCount: 2, doneCount: 1 })
  })
})

describe('reordering', () => {
  const all = ['a', 'b', 'c', 'd']

  it('moves among the visible ids and keeps hidden ones in place', () => {
    expect(moveWithin(all, ['a', 'c', 'd'], 'c', -1)).toEqual(['c', 'b', 'a', 'd'])
    expect(moveWithin(all, ['a', 'c', 'd'], 'a', -1)).toBeNull()
    expect(moveWithin(all, ['a', 'c', 'd'], 'd', 1)).toBeNull()
  })

  it('moves an item to the slot of another one for drag and drop', () => {
    expect(moveBefore(all, 'd', 'b')).toEqual(['a', 'd', 'b', 'c'])
    expect(moveBefore(all, 'a', 'c')).toEqual(['b', 'c', 'a', 'd'])
    expect(moveBefore(all, 'a', 'a')).toBeNull()
    expect(moveBefore(all, 'a', 'zzz')).toBeNull()
  })

  it('renumbers positions from an order', () => {
    expect(applyOrder([item('a', 0), item('b', 1)], ['b', 'a']).map((entry) => [entry.id, entry.position])).toEqual([['b', 0], ['a', 1]])
  })
})

describe('links and reservations', () => {
  it('only accepts https links', () => {
    expect(safeHttpsUrl('https://example.com/a')).toBe('https://example.com/a')
    expect(safeHttpsUrl('http://example.com')).toBeNull()
    expect(safeHttpsUrl('javascript:alert(1)')).toBeNull()
    expect(safeHttpsUrl(null)).toBeNull()
    expect(hostOf('https://www.example.com/x')).toBe('example.com')
  })

  it('hides reservation states from the owner and for non-wishlists', () => {
    const free = item('a', 0)
    expect(reservationState({ kind: 'Wishlist', ownerOnlyView: true }, item('a', 0, { reservedBy: author }))).toBe('hidden')
    expect(reservationState({ kind: 'Checklist', ownerOnlyView: false }, free)).toBe('hidden')
    expect(reservationState({ kind: 'Wishlist', ownerOnlyView: false }, free)).toBe('free')
    expect(reservationState({ kind: 'Wishlist', ownerOnlyView: false }, item('a', 0, { reservedByMe: true, reservedBy: author }))).toBe('mine')
    expect(reservationState({ kind: 'Wishlist', ownerOnlyView: false }, item('a', 0, { reservedBy: author }))).toBe('other')
  })
})

describe('forms', () => {
  it('validates and builds a list body', () => {
    expect(validateListForm(defaultListForm()).title).toBe('lists.form.validation.titleRequired')
    expect(validateListForm({ ...defaultListForm(), title: 'x'.repeat(81) }).title).toBe('lists.form.validation.titleTooLong')
    expect(buildListBody({ title: ' Trip ', description: ' ', kind: 'Checklist', wishlistOwnerUserId: 'u1' })).toEqual({ title: 'Trip', description: null, kind: 'Checklist' })
    expect(buildListBody({ title: 'Mine', description: 'd', kind: 'Wishlist', wishlistOwnerUserId: 'u1' })).toEqual({ title: 'Mine', description: 'd', kind: 'Wishlist', wishlistOwnerUserId: 'u1' })
  })

  it('validates items', () => {
    const form = { ...emptyItemForm(), text: 'Milk' }
    expect(validateItemForm(form, 'en', 'EUR', false)).toEqual({})
    expect(validateItemForm(emptyItemForm(), 'en', 'EUR', false).text).toBe('lists.item.validation.textRequired')
    expect(validateItemForm({ ...form, url: 'http://x.test' }, 'en', 'EUR', false).url).toBe('lists.item.validation.urlInvalid')
    expect(validateItemForm({ ...form, price: 'abc' }, 'en', 'EUR', true).price).toBe('lists.item.validation.priceInvalid')
    expect(validateItemForm({ ...form, price: 'abc' }, 'en', 'EUR', false).price).toBeUndefined()
    expect(validateItemForm({ ...form, dueDate: '2026-02-31' }, 'en', 'EUR', false).dueDate).toBe('lists.item.validation.dueInvalid')
  })

  it('builds an item body with the price in cents only for wishlists', () => {
    const form = { ...emptyItemForm(), text: ' Lamp ', price: '12,50', url: ' https://shop.test/lamp ', assigneeUserId: 'u1' }
    expect(buildItemBody(form, 'nl', 'EUR', true)).toEqual({ text: 'Lamp', note: null, url: 'https://shop.test/lamp', priceCents: 1250, currency: 'EUR', assigneeUserId: 'u1', dueDate: null })
    expect(buildItemBody(form, 'nl', 'EUR', false).priceCents).toBeNull()
    expect(itemPriceText({ priceCents: 1250, currency: 'EUR' }, 'en')).toContain('12.50')
  })

  it('maps error codes to message keys', () => {
    expect(listErrorKey({ status: 409, code: 'already_reserved' })).toBe('lists.errors.alreadyReserved')
    expect(listErrorKey({ status: 409, code: 'limit_reached' })).toBe('lists.errors.limitReached')
    expect(listErrorKey({ status: 403 })).toBe('lists.errors.forbidden')
    expect(listErrorKey({ status: 404 })).toBe('lists.errors.notFound')
    expect(listErrorKey({ status: 500 }, 'lists.errors.addFailed')).toBe('lists.errors.addFailed')
  })
})

describe('calendar integration', () => {
  const entry: CalendarItem = {
    type: 'list_item', id: 'i1', spaceId: 's1', title: 'Book flights', start: '2026-07-20', end: null, allDay: true, timeZone: null,
    myRsvp: null, turning: null, kind: null, userId: null, listId: 'l9',
  }

  it('links a list item to its list, has its own icon and a filter', () => {
    expect(calendarItemLink(entry)).toBe('/spaces/s1/lists/l9')
    expect(calendarIconPaths.list_item).not.toBe(calendarIconPaths.important_date)
    const filters = defaultFilters()
    expect(applyFilters([entry], filters)).toHaveLength(1)
    filters.types.list_item = false
    expect(applyFilters([entry], filters)).toHaveLength(0)
  })
})

describe('translations', () => {
  function keys(value: unknown, prefix = ''): string[] {
    if (value === null || typeof value !== 'object') return [prefix]
    return Object.entries(value as Record<string, unknown>).flatMap(([key, child]) => keys(child, prefix ? `${prefix}.${key}` : key))
  }

  it('has identical lists keys in English and Dutch', () => {
    expect(keys(nl.lists).sort()).toEqual(keys(en.lists).sort())
    expect(nl.calendar.types.list_item).toBeTruthy()
    expect(nl.calendar.filters.lists).toBeTruthy()
  })
})
