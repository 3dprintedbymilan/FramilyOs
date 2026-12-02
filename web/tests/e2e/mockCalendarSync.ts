import type { Page, Route } from '@playwright/test'
import type { CalendarConnection, CalendarProvider } from '../../app/utils/calendarSync'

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
  calls: SyncCall[]
  failList: number
  failNextAction: number
  rateLimitSync: boolean
  authorizeBase: string
}

export function makeConnection(provider: CalendarProvider, overrides: Partial<CalendarConnection> = {}): CalendarConnection {
  return {
    id: `c-${provider}`,
    provider,
    accountEmail: provider === 'google' ? 'sam@gmail.example' : 'sam@outlook.example',
    status: 'active',
    lastSyncAt: '2026-07-15T08:30:00Z',
    lastError: null,
    syncEvents: true,
    syncDates: true,
    showBusy: false,
    ...overrides,
  }
}

export function newCalendarSyncMock(available: CalendarProvider[] = ['google', 'microsoft']): CalendarSyncMock {
  return { available, connections: [], busy: [], calls: [], failList: 0, failNextAction: 0, rateLimitSync: false, authorizeBase: '/__oauth' }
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
          providers: [{ provider: 'google', available: mock.available.includes('google') }, { provider: 'microsoft', available: mock.available.includes('microsoft') }],
          connections: mock.connections,
        },
      })
    }

    if (mock.failNextAction > 0) {
      mock.failNextAction -= 1
      return problem(route, 500)
    }

    if (parts[3] === 'start') {
      const provider = parts[2] as CalendarProvider
      if (!mock.available.includes(provider)) return problem(route, 404, 'provider_unavailable')
      return route.fulfill({ json: { authorizeUrl: `${mock.authorizeBase}/${provider}?state=mock` } })
    }

    const connection = mock.connections.find((item) => item.id === parts[2])
    if (!connection) return problem(route, 404, 'not_found')
    if (parts[3] === 'sync') {
      if (mock.rateLimitSync) return problem(route, 429)
      return route.fulfill({ status: 202 })
    }
    if (method === 'PUT') {
      Object.assign(connection, { syncEvents: body!.syncEvents, syncDates: body!.syncDates, showBusy: body!.showBusy })
      return route.fulfill({ json: connection })
    }
    mock.connections = mock.connections.filter((item) => item !== connection)
    return route.fulfill({ status: 204 })
  })
  return mock
}
