import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'

/*
 * Stateful fake of the Lists API (see the Lists contract). Reservations live in a private ledger and are
 * stripped from every view the wishlist owner gets, mirroring the privacy guarantee of the real API.
 */

export const listsNow = Date.parse('2026-07-15T10:00:00Z')

export type Kind = 'Checklist' | 'BucketList' | 'Wishlist' | 'Shopping' | 'Packing' | 'Custom'

export interface StoredItem {
  id: string
  text: string
  note: string | null
  url: string | null
  priceCents: number | null
  currency: string | null
  done: boolean
  doneAt: string | null
  doneBy: string | null
  assignee: string | null
  dueDate: string | null
  createdBy: string
  createdAt: string
}

export interface StoredList {
  id: string
  title: string
  description: string | null
  kind: Kind
  createdBy: string
  wishlistOwner: string | null
  createdAt: string
  archivedAt: string | null
  items: StoredItem[]
  reservations: Map<string, string>
}

export interface ListsCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface ListsMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  now: number
  members: Map<string, string>
  lists: StoredList[]
  calls: ListsCall[]
  failNextList: number
  failNextToggle: number
  failNextReorder: number
  /** milliseconds to hold back done responses (to look at the optimistic state) */
  toggleDelay: number
  currency: string
  legacy: boolean
  forceError: { match: RegExp, status: number, code?: string, errors?: Record<string, string[]> } | null
}

let counter = 0

export function newListsMock(myRole: ListsMock['myRole'] = 'Member', spaceId = 's1'): ListsMock {
  return {
    spaceId,
    myRole,
    now: listsNow,
    members: new Map([[jamie.userId, 'Jamie'], [alex.userId, 'Alex'], [sam.userId, 'Sam']]),
    lists: [],
    calls: [],
    failNextList: 0,
    failNextToggle: 0,
    failNextReorder: 0,
    toggleDelay: 0,
    currency: 'EUR',
    legacy: false,
    forceError: null,
  }
}

export interface SeedItem {
  id?: string
  text?: string
  note?: string | null
  url?: string | null
  priceCents?: number | null
  done?: boolean
  doneAt?: string | null
  assignee?: string | null
  dueDate?: string | null
  reservedBy?: string
  createdBy?: string
}

export interface SeedList {
  id?: string
  title?: string
  description?: string | null
  kind?: Kind
  createdBy?: string
  wishlistOwner?: string | null
  archivedAt?: string | null
  createdAt?: string
  items?: (string | SeedItem)[]
}

export function seedList(mock: ListsMock, input: SeedList = {}): StoredList {
  counter += 1
  const kind = input.kind ?? 'Checklist'
  const list: StoredList = {
    id: input.id ?? `list-${counter}`,
    title: input.title ?? `List ${counter}`,
    description: input.description ?? null,
    kind,
    createdBy: input.createdBy ?? alex.userId,
    wishlistOwner: kind === 'Wishlist' ? (input.wishlistOwner ?? input.createdBy ?? alex.userId) : null,
    createdAt: input.createdAt ?? new Date(mock.now - 86_400_000 + counter * 1000).toISOString(),
    archivedAt: input.archivedAt ?? null,
    items: [],
    reservations: new Map(),
  }
  ;(input.items ?? []).forEach((raw, index) => {
    const given: SeedItem = typeof raw === 'string' ? { text: raw } : raw
    const id = given.id ?? `${list.id}-i${index + 1}`
    list.items.push({
      id,
      text: given.text ?? `Item ${index + 1}`,
      note: given.note ?? null,
      url: given.url ?? null,
      priceCents: given.priceCents ?? null,
      currency: given.priceCents === undefined || given.priceCents === null ? null : mock.currency,
      done: given.done ?? false,
      doneAt: given.done ? (given.doneAt ?? new Date(mock.now - 3_600_000).toISOString()) : null,
      doneBy: given.done ? jamie.userId : null,
      assignee: given.assignee ?? null,
      dueDate: given.dueDate ?? null,
      createdBy: given.createdBy ?? alex.userId,
      createdAt: new Date(mock.now - 86_400_000).toISOString(),
    })
    if (given.reservedBy) list.reservations.set(id, given.reservedBy)
  })
  mock.lists.push(list)
  return list
}

// ------------------------------------------------------------ views

function author(mock: ListsMock, userId: string) {
  const name = mock.members.get(userId)
  return name
    ? { userId, displayName: name, hasAvatar: false, isFormerMember: false }
    : { userId: null, displayName: 'Former member', hasAvatar: false, isFormerMember: true }
}

const isOwnerView = (list: StoredList) => list.kind === 'Wishlist' && list.wishlistOwner === profile.id
const canManageList = (mock: ListsMock, list: StoredList) => list.createdBy === profile.id || list.wishlistOwner === profile.id || mock.myRole !== 'Member'

export function listView(mock: ListsMock, list: StoredList) {
  return {
    id: list.id,
    spaceId: mock.spaceId,
    title: list.title,
    description: list.description,
    kind: list.kind,
    itemCount: list.items.length,
    doneCount: list.items.filter((item) => item.done).length,
    ownerOnlyView: isOwnerView(list),
    ...(mock.legacy ? {} : { wishlistOwner: list.wishlistOwner ? author(mock, list.wishlistOwner) : null }),
    ...(mock.legacy ? {} : { currency: mock.currency }),
    createdBy: author(mock, list.createdBy),
    createdAt: list.createdAt,
    updatedAt: list.createdAt,
    archivedAt: list.archivedAt,
    canManage: canManageList(mock, list),
  }
}

export function itemView(mock: ListsMock, list: StoredList, item: StoredItem) {
  const hide = isOwnerView(list)
  const reserver = hide ? undefined : list.reservations.get(item.id)
  return {
    id: item.id,
    listId: list.id,
    text: item.text,
    note: item.note,
    url: item.url,
    priceCents: item.priceCents,
    currency: item.currency,
    done: item.done,
    doneAt: item.doneAt,
    doneBy: item.doneBy ? author(mock, item.doneBy) : null,
    position: list.items.indexOf(item),
    assignee: item.assignee ? author(mock, item.assignee) : null,
    dueDate: item.dueDate,
    reservedBy: reserver ? author(mock, reserver) : null,
    reservedByMe: reserver === profile.id,
    createdBy: author(mock, item.createdBy),
    createdAt: item.createdAt,
    canManage: item.createdBy === profile.id || canManageList(mock, list),
  }
}

export const detailView = (mock: ListsMock, list: StoredList) => ({ ...listView(mock, list), items: list.items.map((item) => itemView(mock, list, item)) })

// ------------------------------------------------------------ validation

type Body = Record<string, any>

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  return { items: items.slice(start, start + limit), nextCursor: start + limit < items.length ? String(start + limit) : null }
}

function validateList(body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const title = String(body.title ?? '').trim()
  if (!title || title.length > 80) errors.title = ['The title must be 1 to 80 characters.']
  if (body.description && String(body.description).length > 300) errors.description = ['The description is too long.']
  if (body.kind !== undefined && !['Checklist', 'BucketList', 'Wishlist', 'Shopping', 'Packing', 'Custom'].includes(body.kind)) errors.kind = ['Unknown kind.']
  return Object.keys(errors).length ? errors : null
}

function validateItem(body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const text = String(body.text ?? '').trim()
  if (!text || text.length > 200) errors.text = ['The text must be 1 to 200 characters.']
  if (body.note && String(body.note).length > 500) errors.note = ['The note is too long.']
  if (body.url && !/^https:\/\//i.test(String(body.url))) errors.url = ['Only https links are allowed.']
  if (body.priceCents !== undefined && body.priceCents !== null && !(Number.isInteger(body.priceCents) && body.priceCents >= 0)) errors.priceCents = ['Enter a valid price.']
  if (body.dueDate && !/^\d{4}-\d{2}-\d{2}$/.test(String(body.dueDate))) errors.dueDate = ['Enter a valid date.']
  return Object.keys(errors).length ? errors : null
}

function applyItemFields(mock: ListsMock, item: StoredItem, body: Body) {
  item.text = String(body.text).trim()
  item.note = body.note ? String(body.note).trim() : null
  item.url = body.url ? String(body.url).trim() : null
  item.priceCents = body.priceCents ?? null
  item.currency = body.priceCents === undefined || body.priceCents === null ? null : (body.currency ?? 'EUR')
  item.assignee = body.assigneeUserId ?? null
  item.dueDate = body.dueDate ?? null
}

export async function mockListsApi(page: Page, mock: ListsMock): Promise<ListsMock> {
  await page.route(/\/api\/spaces\/[^/]+\/lists(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , listId, sub, itemId, action] = parts
    const body: Body | undefined = request.postData() ? request.postDataJSON() : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) {
      return problem(route, mock.forceError.status, mock.forceError.code, mock.forceError.errors)
    }

    if (!listId) {
      if (method === 'GET') {
        if (mock.failNextList > 0) {
          mock.failNextList -= 1
          return problem(route, 500)
        }
        const kind = url.searchParams.get('kind')
        const archived = url.searchParams.get('archived') === 'true'
        const wanted = mock.lists.filter((list) => (!!list.archivedAt === archived) && (!kind || list.kind === kind))
        const ordered = [...wanted].sort((a, b) => (a.createdAt < b.createdAt ? 1 : a.createdAt > b.createdAt ? -1 : 0))
        const limit = Math.min(Number(url.searchParams.get('limit') ?? 20), 50)
        const result = paginate(ordered, url.searchParams.get('cursor'), limit)
        return route.fulfill({ json: { items: result.items.map((list) => listView(mock, list)), nextCursor: result.nextCursor } })
      }
      const errors = validateList(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      if (mock.lists.length >= 100) return problem(route, 409, 'limit_reached')
      const owner = body!.kind === 'Wishlist' ? (body!.wishlistOwnerUserId ?? profile.id) : null
      if (owner && owner !== profile.id && mock.myRole === 'Member') return problem(route, 403, 'forbidden')
      counter += 1
      const created = seedList(mock, {
        id: `list-${counter}`,
        title: String(body!.title).trim(),
        description: body!.description ? String(body!.description).trim() : null,
        kind: body!.kind,
        createdBy: profile.id,
        wishlistOwner: owner,
        createdAt: new Date(mock.now + counter * 1000).toISOString(),
      })
      return route.fulfill({ status: 201, json: listView(mock, created) })
    }

    const list = mock.lists.find((entry) => entry.id === listId)
    if (!list) return problem(route, 404, 'not_found')
    const manager = canManageList(mock, list)

    if (!sub || sub === 'archive' || sub === 'unarchive') {
      if (method === 'GET') return route.fulfill({ json: detailView(mock, list) })
      if (!manager) return problem(route, 403, 'forbidden')
      if (method === 'DELETE') {
        mock.lists = mock.lists.filter((entry) => entry !== list)
        return route.fulfill({ status: 204 })
      }
      if (sub === 'archive') list.archivedAt = new Date(mock.now).toISOString()
      else if (sub === 'unarchive') list.archivedAt = null
      else {
        const errors = validateList({ ...body, kind: undefined })
        if (errors) return problem(route, 400, 'validation_failed', errors)
        list.title = String(body!.title).trim()
        list.description = body!.description ? String(body!.description).trim() : null
      }
      return route.fulfill({ json: listView(mock, list) })
    }

    if (sub !== 'items') return problem(route, 404, 'not_found')
    if (list.archivedAt && method !== 'GET') return problem(route, 409, 'list_archived')

    if (!itemId) {
      const errors = validateItem(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      if (list.items.length >= 500) return problem(route, 409, 'limit_reached')
      counter += 1
      const created: StoredItem = {
        id: `${list.id}-n${counter}`, text: '', note: null, url: null, priceCents: null, currency: null, done: false, doneAt: null,
        doneBy: null, assignee: null, dueDate: null, createdBy: profile.id, createdAt: new Date(mock.now).toISOString(),
      }
      applyItemFields(mock, created, body!)
      list.items.push(created)
      return route.fulfill({ status: 201, json: itemView(mock, list, created) })
    }

    if (itemId === 'reorder') {
      if (mock.failNextReorder > 0) {
        mock.failNextReorder -= 1
        return problem(route, 500)
      }
      const ids: string[] = body!.itemIds ?? []
      const known = list.items.map((item) => item.id)
      if (ids.length !== known.length || new Set(ids).size !== ids.length || ids.some((id) => !known.includes(id))) return problem(route, 400, 'invalid_order')
      list.items = ids.map((id) => list.items.find((item) => item.id === id)!)
      return route.fulfill({ json: detailView(mock, list) })
    }

    const item = list.items.find((entry) => entry.id === itemId)
    if (!item) return problem(route, 404, 'not_found')

    if (!action) {
      if (!(item.createdBy === profile.id || manager)) return problem(route, 403, 'forbidden')
      if (method === 'DELETE') {
        list.items = list.items.filter((entry) => entry !== item)
        list.reservations.delete(item.id)
        return route.fulfill({ status: 204 })
      }
      const errors = validateItem(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      applyItemFields(mock, item, body!)
      return route.fulfill({ json: itemView(mock, list, item) })
    }

    if (action === 'done') {
      if (mock.toggleDelay) await new Promise((resolve) => setTimeout(resolve, mock.toggleDelay))
      if (mock.failNextToggle > 0) {
        mock.failNextToggle -= 1
        return problem(route, 500)
      }
      if (list.kind === 'Wishlist' && !isOwnerView(list)) return problem(route, 403, 'forbidden')
      item.done = Boolean(body!.done)
      item.doneAt = item.done ? new Date(mock.now).toISOString() : null
      item.doneBy = item.done ? profile.id : null
      return route.fulfill({ json: itemView(mock, list, item) })
    }

    if (action === 'reserve') {
      if (list.kind !== 'Wishlist') return problem(route, 404, 'not_found')
      if (isOwnerView(list)) return problem(route, 403, 'forbidden')
      const holder = list.reservations.get(item.id)
      if (method === 'PUT') {
        if (holder && holder !== profile.id) return problem(route, 409, 'already_reserved')
        list.reservations.set(item.id, profile.id)
      }
      else {
        if (holder && holder !== profile.id && mock.myRole === 'Member') return problem(route, 403, 'forbidden')
        list.reservations.delete(item.id)
      }
      return route.fulfill({ json: itemView(mock, list, item) })
    }

    return problem(route, 404, 'not_found')
  })
  return mock
}
