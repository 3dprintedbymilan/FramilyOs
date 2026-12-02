import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie } from './mockFeed'

export const calendarNow = Date.parse('2026-07-15T10:00:00Z')

export interface StoredCalendarItem {
  type: 'event' | 'birthday' | 'important_date' | 'list_item' | 'trip' | 'trip_item' | 'festival' | 'external'
  id: string
  spaceId: string
  spaceName?: string
  title: string
  start: string
  end?: string | null
  allDay?: boolean
  timeZone?: string | null
  myRsvp?: string | null
  turning?: number | null
  kind?: string | null
  userId?: string | null
  listId?: string | null
  tripId?: string | null
  connectionId?: string
  calendarName?: string
  location?: string | null
}

export interface StoredDate {
  id: string
  spaceId: string
  title: string
  date: string
  kind: string
  repeatsYearly: boolean
  remindDaysBefore: number
  notes: string | null
  createdBy: string
}

export interface CalendarCall {
  method: string
  path: string
  query: string
  body: unknown
}

export interface CalendarMock {
  spaceId: string
  spaceType: string
  myRole: 'Owner' | 'Admin' | 'Member'
  items: StoredCalendarItem[]
  dates: StoredDate[]
  calls: CalendarCall[]
  failNextCalendar: number
  failNextDatesList: number
  feed: { url: string | null, enabled: boolean }
  failFeed: boolean
  forceDateError: { status: number, code?: string, errors?: Record<string, string[]> } | null
  counter: number
}

export function newCalendarMock(myRole: CalendarMock['myRole'] = 'Member', spaceId = 's1'): CalendarMock {
  return {
    spaceId,
    spaceType: 'Friends',
    myRole,
    items: [],
    dates: [],
    calls: [],
    failNextCalendar: 0,
    failNextDatesList: 0,
    feed: { url: null, enabled: false },
    failFeed: false,
    forceDateError: null,
    counter: 0,
  }
}

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ status, ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

const authors: Record<string, { userId: string, displayName: string, hasAvatar: boolean, isFormerMember: boolean }> = {
  [jamie.userId]: { ...jamie, isFormerMember: false },
  [alex.userId]: { ...alex, isFormerMember: false },
}

function dateView(mock: CalendarMock, stored: StoredDate) {
  const admin = mock.myRole !== 'Member'
  return {
    id: stored.id,
    spaceId: stored.spaceId,
    title: stored.title,
    date: stored.date,
    kind: stored.kind,
    repeatsYearly: stored.repeatsYearly,
    remindDaysBefore: stored.remindDaysBefore,
    notes: stored.notes,
    createdBy: authors[stored.createdBy] ?? authors[alex.userId],
    createdAt: '2026-06-01T10:00:00Z',
    canManage: stored.createdBy === profile.id || admin,
  }
}

function itemView(item: StoredCalendarItem) {
  if (item.type === 'external') {
    return {
      type: item.type,
      id: item.id,
      connectionId: item.connectionId ?? 'c-google',
      calendarName: item.calendarName ?? 'Personal',
      title: item.title,
      start: item.start,
      end: item.end ?? null,
      allDay: item.allDay ?? false,
      location: item.location ?? null,
    }
  }
  return {
    type: item.type,
    id: item.id,
    spaceId: item.spaceId,
    spaceName: item.spaceName ?? 'Beach house',
    title: item.title,
    start: item.start,
    end: item.end ?? null,
    allDay: item.allDay ?? (item.type !== 'event' && item.type !== 'trip_item'),
    timeZone: item.timeZone ?? (item.type === 'event' ? 'Europe/Brussels' : null),
    myRsvp: item.myRsvp ?? null,
    turning: item.turning ?? null,
    kind: item.kind ?? null,
    userId: item.userId ?? null,
    listId: item.listId ?? null,
    tripId: item.tripId ?? null,
  }
}

function validate(body: Record<string, unknown>): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const title = String(body.title ?? '').trim()
  if (!title || title.length > 80) errors.title = ['The title must be 1 to 80 characters.']
  if (!/^\d{4}-\d{2}-\d{2}$/.test(String(body.date ?? ''))) errors.date = ['Enter a valid date.']
  if (!['Anniversary', 'Milestone', 'Custom'].includes(String(body.kind))) errors.kind = ['Unknown kind.']
  if (![0, 1, 7].includes(Number(body.remindDaysBefore))) errors.remindDaysBefore = ['Unknown reminder.']
  if (body.notes && String(body.notes).length > 300) errors.notes = ['Notes are too long.']
  return Object.keys(errors).length ? errors : null
}

export async function mockCalendarApi(page: Page, mock: CalendarMock) {
  await page.route(/\/api\/(me\/calendar|me\/calendar-feed|spaces\/[^/]+\/(calendar|important-dates))(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const path = url.pathname.replace(/^\/api\//, '')
    const parts = path.split('/')
    const body = request.postData() ? request.postDataJSON() as Record<string, unknown> : undefined
    mock.calls.push({ method, path, query: url.search, body })

    if (parts[0] === 'me' && parts[1] === 'calendar-feed') {
      if (mock.failFeed) return problem(route, 500)
      if (method === 'GET') return route.fulfill({ json: mock.feed })
      if (method === 'POST') {
        mock.counter += 1
        mock.feed = { url: `https://framily.example.test/api/calendar/feed/token-${mock.counter}.ics`, enabled: true }
        return route.fulfill({ json: mock.feed })
      }
      mock.feed = { url: null, enabled: false }
      return route.fulfill({ status: 204 })
    }

    const isGlobal = parts[0] === 'me'
    const sub = isGlobal ? 'calendar' : parts[2]
    if (sub === 'calendar') {
      if (mock.failNextCalendar > 0) {
        mock.failNextCalendar -= 1
        return problem(route, 500)
      }
      const from = url.searchParams.get('from') ?? ''
      const to = url.searchParams.get('to') ?? ''
      const days = (Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000
      if (!/^\d{4}-\d{2}-\d{2}$/.test(from) || !/^\d{4}-\d{2}-\d{2}$/.test(to) || days > 93 || days < 0) return problem(route, 400, 'invalid_range')
      const fromMs = Date.parse(`${from}T00:00:00Z`)
      const toMs = Date.parse(`${to}T00:00:00Z`) + 86_400_000
      const inRange = mock.items
        .filter((item) => (isGlobal ? true : item.type !== 'external' && item.spaceId === parts[1]))
        .filter((item) => item.type !== 'external' || url.searchParams.get('external') !== 'false')
        .filter((item) => {
          const timed = item.type === 'event' || item.type === 'trip_item' || (item.type === 'external' && !item.allDay)
          const ms = timed ? Date.parse(item.start) : Date.parse(`${item.start}T00:00:00Z`)
          return ms >= fromMs && ms < toMs
        })
        .sort((a, b) => a.start.localeCompare(b.start))
      return route.fulfill({ json: { items: inRange.map(itemView) } })
    }

    if (parts[1] !== mock.spaceId) return problem(route, 404, 'not_found')
    const dateId = parts[3]

    if (!dateId) {
      if (method === 'GET') {
        if (mock.failNextDatesList > 0) {
          mock.failNextDatesList -= 1
          return problem(route, 500)
        }
        return route.fulfill({ json: mock.dates.map((stored) => dateView(mock, stored)) })
      }
      if (mock.forceDateError) return problem(route, mock.forceDateError.status, mock.forceDateError.code, mock.forceDateError.errors)
      const errors = validate(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      mock.counter += 1
      const created: StoredDate = {
        id: `d${mock.counter}`,
        spaceId: mock.spaceId,
        title: String(body!.title).trim(),
        date: String(body!.date),
        kind: String(body!.kind),
        repeatsYearly: Boolean(body!.repeatsYearly),
        remindDaysBefore: Number(body!.remindDaysBefore),
        notes: body!.notes ? String(body!.notes) : null,
        createdBy: profile.id,
      }
      mock.dates.push(created)
      return route.fulfill({ status: 201, json: dateView(mock, created) })
    }

    const stored = mock.dates.find((item) => item.id === dateId)
    if (!stored) return problem(route, 404, 'not_found')
    const view = dateView(mock, stored)
    if (!view.canManage) return problem(route, 403, 'forbidden')
    if (mock.forceDateError) return problem(route, mock.forceDateError.status, mock.forceDateError.code, mock.forceDateError.errors)
    if (method === 'DELETE') {
      mock.dates = mock.dates.filter((item) => item !== stored)
      return route.fulfill({ status: 204 })
    }
    const errors = validate(body!)
    if (errors) return problem(route, 400, 'validation_failed', errors)
    Object.assign(stored, {
      title: String(body!.title).trim(),
      date: String(body!.date),
      kind: String(body!.kind),
      repeatsYearly: Boolean(body!.repeatsYearly),
      remindDaysBefore: Number(body!.remindDaysBefore),
      notes: body!.notes ? String(body!.notes) : null,
    })
    return route.fulfill({ json: dateView(mock, stored) })
  })
  return mock
}
