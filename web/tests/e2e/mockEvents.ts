import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'

type Author = typeof alex
export type Status = 'Going' | 'Maybe' | 'Declined'

export const fixedNow = Date.parse('2026-07-15T10:00:00Z')

export interface StoredEvent {
  id: string
  title: string
  description: string | null
  startsAt: string
  endsAt: string | null
  timeZone: string
  allDay: boolean
  location: string | null
  coverImageKey: string | null
  capacity: number | null
  rsvpClosed: boolean
  createdBy: Author
  createdAt: string
  updatedAt: string | null
  rsvps: Map<string, { status: Status, respondedAt: string }>
  excluded: Set<string>
}

export interface EventsCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface EventsMock {
  spaceId: string
  spaceName: string
  myRole: 'Owner' | 'Admin' | 'Member'
  now: number
  events: StoredEvent[]
  calls: EventsCall[]
  failNextList: number
}

const people: Record<string, Author> = {
  [jamie.userId]: jamie,
  [alex.userId]: alex,
  [sam.userId]: sam,
}

let counter = 0

export function newEventsMock(myRole: EventsMock['myRole'] = 'Member', spaceId = 's1'): EventsMock {
  return { spaceId, spaceName: 'Beach house', myRole, now: fixedNow, events: [], calls: [], failNextList: 0 }
}

export function at(mock: EventsMock, days: number, hour = 18, minute = 0): string {
  const base = new Date(mock.now)
  return new Date(Date.UTC(base.getUTCFullYear(), base.getUTCMonth(), base.getUTCDate() + days, hour, minute)).toISOString()
}

export function seedEvent(mock: EventsMock, input: Partial<Omit<StoredEvent, 'rsvps' | 'excluded'>> & { rsvps?: Record<string, Status> } = {}): StoredEvent {
  counter += 1
  const event: StoredEvent = {
    id: input.id ?? `event-${counter}`,
    title: input.title ?? `Event ${counter}`,
    description: input.description ?? null,
    startsAt: input.startsAt ?? at(mock, counter),
    endsAt: input.endsAt ?? null,
    timeZone: input.timeZone ?? 'Europe/Brussels',
    allDay: input.allDay ?? false,
    location: input.location ?? null,
    coverImageKey: input.coverImageKey ?? null,
    capacity: input.capacity ?? null,
    rsvpClosed: input.rsvpClosed ?? false,
    createdBy: input.createdBy ?? alex,
    createdAt: input.createdAt ?? new Date(mock.now - 86_400_000).toISOString(),
    updatedAt: null,
    rsvps: new Map(Object.entries(input.rsvps ?? {}).map(([userId, status]) => [userId, { status, respondedAt: new Date(mock.now - 3_600_000).toISOString() }])),
    excluded: new Set(),
  }
  mock.events.push(event)
  return event
}

export function respond(event: StoredEvent, userId: string, status: Status) {
  event.rsvps.set(userId, { status, respondedAt: new Date().toISOString() })
}

function count(event: StoredEvent, status: Status) {
  return [...event.rsvps.values()].filter((rsvp) => rsvp.status === status).length
}

export function eventView(mock: EventsMock, event: StoredEvent) {
  return {
    id: event.id,
    spaceId: mock.spaceId,
    title: event.title,
    description: event.description,
    startsAt: event.startsAt,
    endsAt: event.endsAt,
    timeZone: event.timeZone,
    allDay: event.allDay,
    location: event.location,
    coverImageUrl: event.coverImageKey ? `https://storage.test/read/${event.coverImageKey}.png` : null,
    coverImageKey: event.coverImageKey,
    capacity: event.capacity,
    rsvpClosed: event.rsvpClosed,
    createdBy: event.createdBy,
    createdAt: event.createdAt,
    updatedAt: event.updatedAt,
    goingCount: count(event, 'Going'),
    maybeCount: count(event, 'Maybe'),
    declinedCount: count(event, 'Declined'),
    myRsvp: event.rsvps.get(profile.id)?.status ?? null,
    canManage: event.createdBy.userId === profile.id || mock.myRole !== 'Member',
  }
}

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  return { items: items.slice(start, start + limit), nextCursor: start + limit < items.length ? String(start + limit) : null }
}

const end = (event: StoredEvent) => Date.parse(event.endsAt ?? event.startsAt)

export async function mockEventsApi(page: Page, mock: EventsMock): Promise<EventsMock> {
  const visible = () => mock.events.filter((event) => !event.excluded.has(profile.id))
  const manage = (event: StoredEvent) => event.createdBy.userId === profile.id || mock.myRole !== 'Member'

  await page.route('**/api/events/upcoming**', async (route) => {
    const limit = Number(new URL(route.request().url()).searchParams.get('limit') ?? 10)
    const items = visible()
      .filter((event) => end(event) >= mock.now)
      .sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))
      .slice(0, limit)
      .map((event) => ({ event: eventView(mock, event), spaceName: mock.spaceName }))
    return route.fulfill({ json: items })
  })

  await page.route(/\/api\/spaces\/[^/]+\/events(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , eventId, sub, userId, action] = parts
    const body = request.postData() ? request.postDataJSON() : undefined
    mock.calls.push({ method, path: parts.slice(2).join('/'), body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')

    if (!eventId) {
      if (method === 'GET') {
        if (mock.failNextList > 0) {
          mock.failNextList -= 1
          return problem(route, 500)
        }
        const from = url.searchParams.get('from')
        const to = url.searchParams.get('to')
        const limit = Number(url.searchParams.get('limit') ?? 20)
        const cursor = url.searchParams.get('cursor')
        let list = visible()
        if (from && to) {
          list = list
            .filter((event) => end(event) >= Date.parse(from) && Date.parse(event.startsAt) < Date.parse(to))
            .sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))
          return route.fulfill({ json: { items: list.map((event) => eventView(mock, event)), nextCursor: null } })
        }
        if (url.searchParams.get('order') === 'desc') {
          list = list.filter((event) => end(event) < Date.parse(to ?? new Date(mock.now).toISOString()))
            .sort((a, b) => Date.parse(b.startsAt) - Date.parse(a.startsAt))
        }
        else {
          list = list.filter((event) => end(event) >= mock.now).sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))
        }
        const result = paginate(list, cursor, limit)
        return route.fulfill({ json: { items: result.items.map((event) => eventView(mock, event)), nextCursor: result.nextCursor } })
      }
      const errors: Record<string, string[]> = {}
      if (!String(body.title ?? '').trim()) errors.Title = ['Title is required.']
      if (body.endsAt && Date.parse(body.endsAt) <= Date.parse(body.startsAt)) errors.EndsAt = ['End must be after the start.']
      if (Date.parse(body.startsAt) < mock.now - 86_400_000) errors.StartsAt = ['Start may not be more than a day in the past.']
      if (body.coverImageKey && !String(body.coverImageKey).startsWith(`spaces/${spaceId}/${profile.id}/`)) errors.CoverImageKey = ['Unknown image.']
      if (Object.keys(errors).length) return problem(route, 400, 'validation', errors)
      const created = seedEvent(mock, {
        title: body.title.trim(),
        description: body.description ?? null,
        startsAt: body.startsAt,
        endsAt: body.endsAt ?? null,
        timeZone: body.timeZone,
        allDay: !!body.allDay,
        location: body.location ?? null,
        capacity: body.capacity ?? null,
        coverImageKey: body.coverImageKey ?? null,
        createdBy: jamie,
        createdAt: new Date(mock.now).toISOString(),
      })
      return route.fulfill({ status: 201, json: eventView(mock, created) })
    }

    const event = visible().find((item) => item.id === eventId)
    if (!event) return problem(route, 404, 'not_found')

    if (!sub) {
      if (method === 'GET') return route.fulfill({ json: eventView(mock, event) })
      if (!manage(event)) return problem(route, 403, 'forbidden')
      if (method === 'DELETE') {
        mock.events = mock.events.filter((item) => item !== event)
        return route.fulfill({ status: 204 })
      }
      const errors: Record<string, string[]> = {}
      if (!String(body.title ?? '').trim()) errors.Title = ['Title is required.']
      if (body.endsAt && Date.parse(body.endsAt) <= Date.parse(body.startsAt)) errors.EndsAt = ['End must be after the start.']
      if (Object.keys(errors).length) return problem(route, 400, 'validation', errors)
      Object.assign(event, {
        title: body.title.trim(),
        description: body.description ?? null,
        startsAt: body.startsAt,
        endsAt: body.endsAt ?? null,
        timeZone: body.timeZone,
        allDay: !!body.allDay,
        location: body.location ?? null,
        capacity: body.capacity ?? null,
        coverImageKey: body.coverImageKey ?? null,
        rsvpClosed: body.rsvpClosed ?? event.rsvpClosed,
        updatedAt: new Date(mock.now).toISOString(),
      })
      return route.fulfill({ json: eventView(mock, event) })
    }

    if (sub === 'rsvp') {
      if (event.rsvpClosed) return problem(route, 409, 'rsvp_closed')
      if (method === 'DELETE') {
        event.rsvps.delete(profile.id)
        return route.fulfill({ status: 204 })
      }
      const status = body.status as Status
      if (!['Going', 'Maybe', 'Declined'].includes(status)) return problem(route, 400, 'validation')
      if (status === 'Going' && event.capacity !== null && event.rsvps.get(profile.id)?.status !== 'Going' && count(event, 'Going') >= event.capacity) {
        return problem(route, 409, 'event_full')
      }
      respond(event, profile.id, status)
      return route.fulfill({ json: eventView(mock, event) })
    }

    if (sub === 'attendees' && !userId) {
      const order: Status[] = ['Going', 'Maybe', 'Declined']
      const list = [...event.rsvps.entries()]
        .map(([id, rsvp]) => ({ user: people[id] ?? { userId: id, displayName: id, hasAvatar: false }, status: rsvp.status, respondedAt: rsvp.respondedAt }))
        .sort((a, b) => order.indexOf(a.status) - order.indexOf(b.status))
      return route.fulfill({ json: list })
    }

    if (sub === 'attendees' && userId) {
      if (!manage(event)) return problem(route, 403, 'forbidden')
      if (action === 'restore') event.excluded.delete(userId)
      else {
        event.rsvps.delete(userId)
        event.excluded.add(userId)
      }
      return route.fulfill({ status: 204 })
    }

    if (sub === 'exclusions') {
      if (!manage(event)) return problem(route, 403, 'forbidden')
      return route.fulfill({ json: [...event.excluded].map((id) => people[id]).filter(Boolean) })
    }

    return problem(route, 404)
  })

  return mock
}
