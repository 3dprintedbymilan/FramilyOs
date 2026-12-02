import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'
import { seedList } from './mockLists'
import type { ListsMock } from './mockLists'

/*
 * Stateful fake of the Trips API (see the Trips contract): trips, participants, itinerary, bookings, budget and packing.
 * Confirmation codes are stripped for people who are not participants, like the real API does.
 */

export const tripsNow = Date.parse('2026-07-15T10:00:00Z')

export type TripStatus = 'Planning' | 'Booked' | 'Ongoing' | 'Done' | 'Cancelled'

export interface StoredItinerary {
  id: string
  day: string
  startTime: string | null
  endTime: string | null
  title: string
  location: string | null
  notes: string | null
  url: string | null
  kind: string
  createdBy: string
}

export interface StoredBooking {
  id: string
  kind: string
  title: string
  provider: string | null
  confirmationCode: string | null
  startsAt: string | null
  endsAt: string | null
  location: string | null
  url: string | null
  costCents: number | null
  currency: string
  paidBy: string | null
  sharedExpenseId: string | null
  notes: string | null
  status: 'Idea' | 'Booked' | 'Cancelled'
  createdBy: string
}

export interface StoredTrip {
  id: string
  name: string
  destination: string | null
  startDate: string | null
  endDate: string | null
  description: string | null
  status: TripStatus
  budgetCents: number | null
  currency: string
  participants: string[]
  createdBy: string
  createdAt: string
  itinerary: StoredItinerary[]
  bookings: StoredBooking[]
  packingListIds: string[]
}

export interface TripsCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface PackingStore {
  create: (tripId: string, title: string, items: string[]) => { id: string, title: string }
  lists: (tripId: string) => { id: string, title: string, itemCount: number, doneCount: number, tripId: string, items: { id: string, done: boolean }[] }[]
}

export interface TripsMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  now: number
  members: Map<string, string>
  trips: StoredTrip[]
  calls: TripsCall[]
  failNextList: number
  failNextItinerary: number
  failNextReorder: number
  failNextBudget: number
  forceError: { match: RegExp, status: number, code?: string, errors?: Record<string, string[]> } | null
  packing: PackingStore | null
}

let counter = 0

export function newTripsMock(myRole: TripsMock['myRole'] = 'Member', spaceId = 's1'): TripsMock {
  return {
    spaceId,
    myRole,
    now: tripsNow,
    members: new Map([[jamie.userId, 'Jamie'], [alex.userId, 'Alex'], [sam.userId, 'Sam']]),
    trips: [],
    calls: [],
    failNextList: 0,
    failNextItinerary: 0,
    failNextReorder: 0,
    failNextBudget: 0,
    forceError: null,
    packing: null,
  }
}

export interface SeedTrip {
  id?: string
  name?: string
  destination?: string | null
  startDate?: string | null
  endDate?: string | null
  description?: string | null
  status?: TripStatus
  budgetCents?: number | null
  participants?: string[]
  createdBy?: string
  itinerary?: Partial<StoredItinerary>[]
  bookings?: Partial<StoredBooking>[]
}

export function seedTrip(mock: TripsMock, input: SeedTrip = {}): StoredTrip {
  counter += 1
  const trip: StoredTrip = {
    id: input.id ?? `trip-${counter}`,
    name: input.name ?? `Trip ${counter}`,
    destination: input.destination ?? null,
    startDate: input.startDate ?? null,
    endDate: input.endDate ?? input.startDate ?? null,
    description: input.description ?? null,
    status: input.status ?? 'Planning',
    budgetCents: input.budgetCents ?? null,
    currency: 'EUR',
    participants: input.participants ?? [jamie.userId],
    createdBy: input.createdBy ?? jamie.userId,
    createdAt: new Date(mock.now - 86_400_000 + counter * 1000).toISOString(),
    itinerary: [],
    bookings: [],
    packingListIds: [],
  }
  ;(input.itinerary ?? []).forEach((raw, index) => {
    trip.itinerary.push({
      id: raw.id ?? `${trip.id}-i${index + 1}`,
      day: raw.day ?? trip.startDate ?? '2026-08-01',
      startTime: raw.startTime ?? null,
      endTime: raw.endTime ?? null,
      title: raw.title ?? `Item ${index + 1}`,
      location: raw.location ?? null,
      notes: raw.notes ?? null,
      url: raw.url ?? null,
      kind: raw.kind ?? 'Activity',
      createdBy: raw.createdBy ?? jamie.userId,
    })
  })
  ;(input.bookings ?? []).forEach((raw, index) => {
    trip.bookings.push({
      id: raw.id ?? `${trip.id}-b${index + 1}`,
      kind: raw.kind ?? 'Hotel',
      title: raw.title ?? `Booking ${index + 1}`,
      provider: raw.provider ?? null,
      confirmationCode: raw.confirmationCode ?? null,
      startsAt: raw.startsAt ?? null,
      endsAt: raw.endsAt ?? null,
      location: raw.location ?? null,
      url: raw.url ?? null,
      costCents: raw.costCents ?? null,
      currency: raw.currency ?? 'EUR',
      paidBy: raw.paidBy ?? null,
      sharedExpenseId: raw.sharedExpenseId ?? null,
      notes: raw.notes ?? null,
      status: raw.status ?? 'Idea',
      createdBy: raw.createdBy ?? jamie.userId,
    })
  })
  mock.trips.push(trip)
  return trip
}

// ------------------------------------------------------------ views

export function author(mock: TripsMock, userId: string) {
  const name = mock.members.get(userId)
  return name
    ? { userId, displayName: name, hasAvatar: false, isFormerMember: false }
    : { userId: null, displayName: 'Former member', hasAvatar: false, isFormerMember: true }
}

const dayDiff = (a: string, b: string) => Math.round((Date.parse(`${b}T00:00:00Z`) - Date.parse(`${a}T00:00:00Z`)) / 86_400_000)

function computedStatus(mock: TripsMock, trip: StoredTrip): TripStatus {
  if (trip.status === 'Cancelled' || !trip.startDate) return trip.status
  const today = new Date(mock.now).toISOString().slice(0, 10)
  const end = trip.endDate ?? trip.startDate
  if (today > end) return 'Done'
  if (today >= trip.startDate) return 'Ongoing'
  return trip.status === 'Done' || trip.status === 'Ongoing' ? 'Planning' : trip.status
}

export const canManageTrip = (mock: TripsMock, trip: StoredTrip) => trip.createdBy === profile.id || mock.myRole !== 'Member'
const isParticipant = (trip: StoredTrip) => trip.participants.includes(profile.id)
const spent = (trip: StoredTrip) => trip.bookings.filter((booking) => booking.status !== 'Cancelled').reduce((sum, booking) => sum + (booking.costCents ?? 0), 0)

export function tripView(mock: TripsMock, trip: StoredTrip) {
  const packing = mock.packing?.lists(trip.id) ?? []
  return {
    id: trip.id,
    spaceId: mock.spaceId,
    name: trip.name,
    destination: trip.destination,
    startDate: trip.startDate,
    endDate: trip.endDate,
    description: trip.description,
    coverMediaItemId: null,
    status: computedStatus(mock, trip),
    budgetCents: trip.budgetCents,
    currency: trip.currency,
    participants: trip.participants.map((id) => author(mock, id)),
    createdBy: author(mock, trip.createdBy),
    createdAt: trip.createdAt,
    updatedAt: trip.createdAt,
    canManage: canManageTrip(mock, trip),
    counts: {
      itineraryItems: trip.itinerary.length,
      bookings: trip.bookings.length,
      packingItems: packing.reduce((sum, list) => sum + list.itemCount, 0),
      packedItems: packing.reduce((sum, list) => sum + list.doneCount, 0),
    },
    spentCents: spent(trip),
  }
}

function itineraryView(mock: TripsMock, trip: StoredTrip, item: StoredItinerary) {
  return {
    id: item.id,
    tripId: trip.id,
    day: item.day,
    startTime: item.startTime,
    endTime: item.endTime,
    title: item.title,
    location: item.location,
    notes: item.notes,
    url: item.url,
    kind: item.kind,
    position: trip.itinerary.filter((entry) => entry.day === item.day).indexOf(item),
    createdBy: author(mock, item.createdBy),
    createdAt: trip.createdAt,
  }
}

export function bookingView(mock: TripsMock, trip: StoredTrip, booking: StoredBooking) {
  return {
    id: booking.id,
    tripId: trip.id,
    kind: booking.kind,
    title: booking.title,
    provider: booking.provider,
    confirmationCode: isParticipant(trip) ? booking.confirmationCode : null,
    startsAt: booking.startsAt,
    endsAt: booking.endsAt,
    location: booking.location,
    url: booking.url,
    costCents: booking.costCents,
    currency: booking.currency,
    paidBy: booking.paidBy ? author(mock, booking.paidBy) : null,
    sharedExpenseId: booking.sharedExpenseId,
    notes: booking.notes,
    status: booking.status,
    createdBy: author(mock, booking.createdBy),
    createdAt: trip.createdAt,
  }
}

// ------------------------------------------------------------ validation

type Body = Record<string, any>

export function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

const isDate = (value: unknown) => typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)

function validateTrip(body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const name = String(body.name ?? '').trim()
  if (!name || name.length > 80) errors.name = ['The name must be 1 to 80 characters.']
  if (body.destination && String(body.destination).length > 100) errors.destination = ['The destination is too long.']
  if (body.startDate && !isDate(body.startDate)) errors.startDate = ['Enter a valid date.']
  if (body.endDate && !isDate(body.endDate)) errors.endDate = ['Enter a valid date.']
  if (body.startDate && body.endDate && isDate(body.startDate) && isDate(body.endDate)) {
    const length = dayDiff(body.startDate, body.endDate) + 1
    if (length < 1) errors.endDate = ['The end date cannot be before the start date.']
    else if (length > 60) errors.endDate = ['A trip can last at most 60 days.']
  }
  if (body.budgetCents !== undefined && body.budgetCents !== null && !(Number.isInteger(body.budgetCents) && body.budgetCents >= 0)) errors.budgetCents = ['Enter a valid budget.']
  return Object.keys(errors).length ? errors : null
}

function validateItinerary(trip: StoredTrip, body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const title = String(body.title ?? '').trim()
  if (!title || title.length > 100) errors.title = ['The title must be 1 to 100 characters.']
  if (!isDate(body.day)) errors.day = ['Enter a valid day.']
  else if (trip.startDate && trip.endDate && (body.day < trip.startDate || body.day > trip.endDate)) errors.day = ['The day must be within the trip dates.']
  for (const field of ['startTime', 'endTime']) {
    if (body[field] && !/^([01]\d|2[0-3]):[0-5]\d$/.test(body[field])) errors[field] = ['Enter a valid time.']
  }
  if (body.url && !/^https:\/\//i.test(String(body.url))) errors.url = ['Only https links are allowed.']
  if (!['Activity', 'Transport', 'Stay', 'Food', 'Other'].includes(body.kind)) errors.kind = ['Unknown kind.']
  return Object.keys(errors).length ? errors : null
}

function validateBooking(body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const title = String(body.title ?? '').trim()
  if (!title || title.length > 100) errors.title = ['The title must be 1 to 100 characters.']
  if (!['Flight', 'Train', 'Hotel', 'Car', 'Activity', 'Other'].includes(body.kind)) errors.kind = ['Unknown kind.']
  if (body.status && !['Idea', 'Booked', 'Cancelled'].includes(body.status)) errors.status = ['Unknown status.']
  if (body.confirmationCode && String(body.confirmationCode).length > 40) errors.confirmationCode = ['The code is too long.']
  if (body.url && !/^https:\/\//i.test(String(body.url))) errors.url = ['Only https links are allowed.']
  if (body.costCents !== undefined && body.costCents !== null && !(Number.isInteger(body.costCents) && body.costCents >= 0)) errors.costCents = ['Enter a valid amount.']
  if (body.startsAt && body.endsAt && body.endsAt < body.startsAt) errors.endsAt = ['The end cannot be before the start.']
  return Object.keys(errors).length ? errors : null
}

export const packingTemplateItems: Record<string, string[]> = {
  beach: ['Sunscreen', 'Swimsuit', 'Beach towel'],
  city: ['Walking shoes', 'Power bank'],
  camping: ['Tent', 'Sleeping bag'],
  winter: ['Warm coat', 'Gloves'],
  festival: ['Ear plugs', 'Poncho'],
}

/** Backs the packing endpoints with the lists mock, so ticking items off goes through the Lists endpoints like in the real API. */
export function linkPacking(mock: TripsMock, listsMock: ListsMock) {
  const owner = new Map<string, string>()
  mock.packing = {
    create(tripId, title, items) {
      const list = seedList(listsMock, { title, kind: 'Packing', createdBy: jamie.userId, items })
      owner.set(list.id, tripId)
      const trip = mock.trips.find((entry) => entry.id === tripId)
      trip?.packingListIds.push(list.id)
      return { id: list.id, title: list.title }
    },
    lists(tripId) {
      return listsMock.lists
        .filter((list) => owner.get(list.id) === tripId)
        .map((list) => ({
          id: list.id, title: list.title, itemCount: list.items.length, doneCount: list.items.filter((item) => item.done).length, tripId,
          items: list.items.map((item) => ({ id: item.id, done: item.done })),
        }))
    },
  }
  return { attach: (tripId: string, listId: string) => owner.set(listId, tripId) }
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  return { items: items.slice(start, start + limit), nextCursor: start + limit < items.length ? String(start + limit) : null }
}

export async function mockTripsApi(page: Page, mock: TripsMock): Promise<TripsMock> {
  await page.route(/\/api\/spaces\/[^/]+\/trips(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , tripId, sub, subId, action] = parts
    const body: Body | undefined = request.postData() ? request.postDataJSON() : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) {
      return problem(route, mock.forceError.status, mock.forceError.code, mock.forceError.errors)
    }

    if (!tripId) {
      if (method === 'GET') {
        if (mock.failNextList > 0) {
          mock.failNextList -= 1
          return problem(route, 500)
        }
        const status = url.searchParams.get('status')
        const wanted = mock.trips.filter((trip) => !status || computedStatus(mock, trip) === status)
        const limit = Math.min(Number(url.searchParams.get('limit') ?? 20), 50)
        const result = paginate(wanted, url.searchParams.get('cursor'), limit)
        return route.fulfill({ json: { items: result.items.map((trip) => tripView(mock, trip)), nextCursor: result.nextCursor } })
      }
      const errors = validateTrip(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      if (mock.trips.length >= 100) return problem(route, 409, 'limit_reached')
      const created = seedTrip(mock, {
        id: `trip-new-${++counter}`,
        name: String(body!.name).trim(),
        destination: body!.destination ?? null,
        startDate: body!.startDate ?? null,
        endDate: body!.endDate ?? null,
        description: body!.description ?? null,
        budgetCents: body!.budgetCents ?? null,
        createdBy: profile.id,
        participants: [profile.id],
      })
      return route.fulfill({ status: 201, json: tripView(mock, created) })
    }

    const trip = mock.trips.find((entry) => entry.id === tripId)
    if (!trip) return problem(route, 404, 'not_found')

    if (!sub) {
      if (method === 'GET') return route.fulfill({ json: tripView(mock, trip) })
      if (method === 'DELETE') {
        if (!canManageTrip(mock, trip)) return problem(route, 403, 'forbidden')
        mock.trips = mock.trips.filter((entry) => entry !== trip)
        return route.fulfill({ status: 204 })
      }
      if (!canManageTrip(mock, trip) && !isParticipant(trip)) return problem(route, 403, 'forbidden')
      const errors = validateTrip(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      trip.name = String(body!.name).trim()
      trip.destination = body!.destination ?? null
      trip.startDate = body!.startDate ?? null
      trip.endDate = body!.endDate ?? null
      trip.description = body!.description ?? null
      trip.budgetCents = body!.budgetCents ?? null
      if (body!.currency) trip.currency = body!.currency
      if (body!.status && ['Planning', 'Booked'].includes(body!.status) && trip.status !== 'Cancelled') trip.status = body!.status
      return route.fulfill({ json: tripView(mock, trip) })
    }

    if (sub === 'cancel') {
      if (!canManageTrip(mock, trip)) return problem(route, 403, 'forbidden')
      trip.status = 'Cancelled'
      return route.fulfill({ json: tripView(mock, trip) })
    }

    if (sub === 'participants') {
      const target = subId
      if (!target || !mock.members.has(target)) return problem(route, 404, 'not_found')
      if (target !== profile.id && !canManageTrip(mock, trip)) return problem(route, 403, 'forbidden')
      if (method === 'PUT') {
        if (!trip.participants.includes(target)) trip.participants.push(target)
      }
      else {
        trip.participants = trip.participants.filter((id) => id !== target)
      }
      return route.fulfill({ json: tripView(mock, trip) })
    }

    if (sub === 'itinerary') {
      if (method === 'GET') {
        if (mock.failNextItinerary > 0) {
          mock.failNextItinerary -= 1
          return problem(route, 500)
        }
        const days = [...new Set(trip.itinerary.map((item) => item.day))].sort().map((day) => ({
          day,
          items: trip.itinerary
            .filter((item) => item.day === day)
            .sort((a, b) => (a.startTime ?? '99:99').localeCompare(b.startTime ?? '99:99'))
            .map((item) => itineraryView(mock, trip, item)),
        }))
        return route.fulfill({ json: { days } })
      }
      if (!isParticipant(trip)) return problem(route, 403, 'forbidden')
      if (subId === 'reorder') {
        if (mock.failNextReorder > 0) {
          mock.failNextReorder -= 1
          return problem(route, 500)
        }
        const ids: string[] = body!.itemIds ?? []
        const known = trip.itinerary.filter((item) => item.day === body!.day).map((item) => item.id)
        if (ids.length !== known.length || new Set(ids).size !== ids.length || ids.some((id) => !known.includes(id))) return problem(route, 400, 'invalid_order')
        const others = trip.itinerary.filter((item) => item.day !== body!.day)
        trip.itinerary = [...others, ...ids.map((id) => trip.itinerary.find((item) => item.id === id)!)]
        return route.fulfill({ json: { day: body!.day, itemIds: ids } })
      }
      if (!subId) {
        const errors = validateItinerary(trip, body!)
        if (errors) return problem(route, 400, 'validation_failed', errors)
        if (trip.itinerary.length >= 300) return problem(route, 409, 'limit_reached')
        counter += 1
        const created: StoredItinerary = {
          id: `${trip.id}-n${counter}`,
          day: body!.day,
          startTime: body!.startTime ?? null,
          endTime: body!.endTime ?? null,
          title: String(body!.title).trim(),
          location: body!.location ?? null,
          notes: body!.notes ?? null,
          url: body!.url ?? null,
          kind: body!.kind,
          createdBy: profile.id,
        }
        trip.itinerary.push(created)
        return route.fulfill({ status: 201, json: itineraryView(mock, trip, created) })
      }
      const item = trip.itinerary.find((entry) => entry.id === subId)
      if (!item) return problem(route, 404, 'not_found')
      if (method === 'DELETE') {
        trip.itinerary = trip.itinerary.filter((entry) => entry !== item)
        return route.fulfill({ status: 204 })
      }
      const errors = validateItinerary(trip, body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      Object.assign(item, {
        day: body!.day, startTime: body!.startTime ?? null, endTime: body!.endTime ?? null, title: String(body!.title).trim(),
        location: body!.location ?? null, notes: body!.notes ?? null, url: body!.url ?? null, kind: body!.kind,
      })
      return route.fulfill({ json: itineraryView(mock, trip, item) })
    }

    if (sub === 'bookings') {
      if (method === 'GET' && !subId) return route.fulfill({ json: trip.bookings.map((booking) => bookingView(mock, trip, booking)) })
      if (!isParticipant(trip)) return problem(route, 403, 'forbidden')
      if (action === 'share-expense') {
        const target = trip.bookings.find((entry) => entry.id === subId)
        if (!target) return problem(route, 404, 'not_found')
        if (target.sharedExpenseId) return problem(route, 409, 'already_shared')
        counter += 1
        target.sharedExpenseId = `expense-${counter}`
        return route.fulfill({ json: bookingView(mock, trip, target) })
      }
      if (!subId) {
        const errors = validateBooking(body!)
        if (errors) return problem(route, 400, 'validation_failed', errors)
        counter += 1
        const created: StoredBooking = {
          id: `${trip.id}-nb${counter}`, kind: body!.kind, title: String(body!.title).trim(), provider: body!.provider ?? null, confirmationCode: body!.confirmationCode ?? null,
          startsAt: body!.startsAt ?? null, endsAt: body!.endsAt ?? null, location: body!.location ?? null, url: body!.url ?? null, costCents: body!.costCents ?? null,
          currency: body!.currency ?? trip.currency, paidBy: body!.paidByUserId ?? null, sharedExpenseId: null, notes: body!.notes ?? null, status: body!.status ?? 'Idea', createdBy: profile.id,
        }
        trip.bookings.push(created)
        return route.fulfill({ status: 201, json: bookingView(mock, trip, created) })
      }
      const booking = trip.bookings.find((entry) => entry.id === subId)
      if (!booking) return problem(route, 404, 'not_found')
      if (method === 'DELETE') {
        trip.bookings = trip.bookings.filter((entry) => entry !== booking)
        return route.fulfill({ status: 204 })
      }
      const errors = validateBooking(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      Object.assign(booking, {
        kind: body!.kind, title: String(body!.title).trim(), provider: body!.provider ?? null, confirmationCode: body!.confirmationCode ?? null, startsAt: body!.startsAt ?? null,
        endsAt: body!.endsAt ?? null, location: body!.location ?? null, url: body!.url ?? null, costCents: body!.costCents ?? null, paidBy: body!.paidByUserId ?? null,
        notes: body!.notes ?? null, status: body!.status ?? booking.status,
      })
      return route.fulfill({ json: bookingView(mock, trip, booking) })
    }

    if (sub === 'budget') {
      if (mock.failNextBudget > 0) {
        mock.failNextBudget -= 1
        return problem(route, 500)
      }
      const active = trip.bookings.filter((booking) => booking.status !== 'Cancelled' && booking.costCents)
      const kinds = new Map<string, number>()
      const people = new Map<string, number>()
      for (const booking of active) {
        kinds.set(booking.kind, (kinds.get(booking.kind) ?? 0) + booking.costCents!)
        if (booking.paidBy) people.set(booking.paidBy, (people.get(booking.paidBy) ?? 0) + booking.costCents!)
      }
      const total = spent(trip)
      return route.fulfill({
        json: {
          budgetCents: trip.budgetCents,
          spentCents: total,
          byKind: [...kinds.entries()].map(([kind, cents]) => ({ kind, cents })),
          byPerson: [...people.entries()].map(([userId, paidCents]) => ({ user: author(mock, userId), paidCents })),
          remainingCents: trip.budgetCents === null ? null : trip.budgetCents - total,
        },
      })
    }

    if (sub === 'packing') {
      const store = mock.packing
      if (!store) return problem(route, 404, 'not_found')
      if (method === 'GET') return route.fulfill({ json: store.lists(trip.id) })
      if (!isParticipant(trip)) return problem(route, 403, 'forbidden')
      if (subId === 'from-template') {
        const items = packingTemplateItems[String(body!.template)]
        if (!items) return problem(route, 400, 'validation_failed', { template: ['Unknown template.'] })
        const created = store.create(trip.id, `${String(body!.template)[0]!.toUpperCase()}${String(body!.template).slice(1)} packing list`, items)
        return route.fulfill({ status: 201, json: store.lists(trip.id).find((list) => list.id === created.id) })
      }
      const title = String(body!.title ?? '').trim()
      if (!title || title.length > 80) return problem(route, 400, 'validation_failed', { title: ['The title must be 1 to 80 characters.'] })
      const created = store.create(trip.id, title, [])
      return route.fulfill({ status: 201, json: store.lists(trip.id).find((list) => list.id === created.id) })
    }

    return problem(route, 404, 'not_found')
  })
  return mock
}

export { alex, jamie, sam }
