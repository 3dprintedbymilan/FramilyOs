import type { Page, Route } from '@playwright/test'
import type { AccountCalendar, CalendarConnection, CalendarProvider } from '../../app/utils/calendarSync'

export interface SyncCall {
  method: string
  path: string
  query: string
  body: unknown
}

export interface CalendarSyncMock {
  available: CalendarProvider[]
  connections: CalendarConnection[]
  busy: { start: string, end: string }[]
  accountCalendars: AccountCalendar[]
  calls: SyncCall[]
  failList: number
  failNextAction: number
  failCalendars: number
  rateLimitSync: boolean
  rejectIcloud: boolean
  rejectIcs: boolean
  authorizeBase: string
}

export const defaultAccountCalendars: AccountCalendar[] = [
  { id: 'cal-main', name: 'Sam Personal', primary: true, writable: true, color: '#1a73e8' },
  { id: 'cal-work', name: 'Work', primary: false, writable: true, color: '#0b8043' },
  { id: 'cal-holidays', name: 'Holidays in Belgium', primary: false, writable: false, color: null },
]

const emails: Record<CalendarProvider, string> = {
  google: 'sam@gmail.example',
  microsoft: 'sam@outlook.example',
  icloud: 'sam@icloud.example',
  ics: 'Club calendar',
}

export function makeConnection(provider: CalendarProvider, overrides: Partial<CalendarConnection> = {}): CalendarConnection {
  return {
    id: `c-${provider}`,
    provider,
    accountEmail: emails[provider],
    status: 'active',
    lastSyncAt: '2026-07-15T08:30:00Z',
    lastError: null,
    syncEvents: true,
    syncDates: true,
    showBusy: false,
    targetCalendarId: null,
    targetCalendarName: null,
    importCalendarIds: [],
    importEvents: false,
    ...overrides,
  }
}

export function newCalendarSyncMock(available: CalendarProvider[] = ['google', 'microsoft']): CalendarSyncMock {
  return {
    available,
    connections: [],
    busy: [],
    accountCalendars: defaultAccountCalendars.map((calendar) => ({ ...calendar })),
    calls: [],
    failList: 0,
    failNextAction: 0,
    failCalendars: 0,
    rateLimitSync: false,
    rejectIcloud: false,
    rejectIcs: false,
    authorizeBase: '/__oauth',
  }
}

function problem(route: Route, status: number, code?: string) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ status, ...(code ? { code } : {}) }) })
}

export async function mockCalendarSyncApi(page: Page, mock: CalendarSyncMock) {
  await page.route(/\/api\/(calendar\/connections|me\/calendar\/busy)(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\//, '').split('/')
    const body = request.postData() ? request.postDataJSON() as Record<string, unknown> : undefined
    mock.calls.push({ method, path: url.pathname, query: url.search, body })

    if (parts[0] === 'me') {
      const from = Date.parse(url.searchParams.get('from') ?? '')
      const to = Date.parse(url.searchParams.get('to') ?? '')
      if (Number.isNaN(from) || Number.isNaN(to)) return problem(route, 400, 'invalid_range')
      const items = mock.connections.some((connection) => connection.showBusy)
        ? mock.busy.filter((item) => Date.parse(item.start) < to && Date.parse(item.end) > from)
        : []
      return route.fulfill({ json: { items } })
    }

    if (parts.length === 2 && method === 'GET') {
      if (mock.failList > 0) {
        mock.failList -= 1
        return problem(route, 500)
      }
      return route.fulfill({
        json: {
          providers: [
            { provider: 'google', available: mock.available.includes('google') },
            { provider: 'microsoft', available: mock.available.includes('microsoft') },
            { provider: 'icloud', available: true },
            { provider: 'ics', available: true },
          ],
          connections: mock.connections,
        },
      })
    }

    if (mock.failNextAction > 0 && !(parts[3] === 'calendars')) {
      mock.failNextAction -= 1
      return problem(route, 500)
    }

    if (method === 'POST' && (parts[2] === 'icloud' || parts[2] === 'ics') && parts.length === 3) {
      if (parts[2] === 'icloud') {
        if (mock.rejectIcloud) return problem(route, 401, 'invalid_credentials')
        const connection = makeConnection('icloud', { accountEmail: String(body?.appleId), lastSyncAt: null })
        mock.connections.push(connection)
        return route.fulfill({ status: 201, json: connection })
      }
      if (mock.rejectIcs) return problem(route, 400, 'invalid_url')
      const connection = makeConnection('ics', {
        id: `c-ics-${mock.connections.length + 1}`,
        accountEmail: String(body?.name),
        importEvents: true,
        syncEvents: false,
        syncDates: false,
      })
      mock.connections.push(connection)
      return route.fulfill({ status: 201, json: connection })
    }

    if (parts[3] === 'start') {
      const provider = parts[2] as CalendarProvider
      if (!mock.available.includes(provider)) return problem(route, 404, 'provider_unavailable')
      return route.fulfill({ json: { authorizeUrl: `${mock.authorizeBase}/${provider}?state=mock` } })
    }

    const connection = mock.connections.find((item) => item.id === parts[2])
    if (!connection) return problem(route, 404, 'not_found')
    if (parts[3] === 'calendars') {
      if (mock.failCalendars > 0) {
        mock.failCalendars -= 1
        return problem(route, 502)
      }
      return route.fulfill({ json: mock.accountCalendars })
    }
    if (parts[3] === 'sync') {
      if (mock.rateLimitSync) return problem(route, 429)
      return route.fulfill({ status: 202 })
    }
    if (method === 'PUT') {
      const targetId = (body!.targetCalendarId ?? null) as string | null
      if (targetId && !mock.accountCalendars.some((calendar) => calendar.id === targetId && calendar.writable)) return problem(route, 400, 'not_writable')
      Object.assign(connection, {
        syncEvents: body!.syncEvents,
        syncDates: body!.syncDates,
        showBusy: body!.showBusy,
        targetCalendarId: targetId,
        targetCalendarName: mock.accountCalendars.find((calendar) => calendar.id === targetId)?.name ?? null,
        importCalendarIds: body!.importCalendarIds ?? [],
        importEvents: body!.importEvents ?? false,
        lastSyncAt: connection.lastSyncAt ?? '2026-07-15T09:00:00Z',
      })
      return route.fulfill({ json: connection })
    }
    mock.connections = mock.connections.filter((item) => item !== connection)
    return route.fulfill({ status: 204 })
  })
  return mock
}
