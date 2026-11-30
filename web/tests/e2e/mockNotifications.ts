import type { Page, Route } from '@playwright/test'

export interface MockNotification {
  id: string
  type: string
  spaceId: string | null
  spaceName: string | null
  payload: Record<string, unknown>
  createdAt: string
  readAt: string | null
}

export interface NotificationCall {
  method: string
  path: string
  query: string
}

export interface NotificationsMock {
  items: MockNotification[]
  calls: NotificationCall[]
  countRequests: number
  failNextRead: boolean
  failNextReadAll: boolean
  failNextDismiss: boolean
  failList: boolean
}

let counter = 0

export function makeNotification(input: Partial<MockNotification> = {}): MockNotification {
  counter += 1
  return {
    id: input.id ?? `n-${counter}`,
    type: input.type ?? 'feed.comment',
    spaceId: input.spaceId === undefined ? 'space-1' : input.spaceId,
    spaceName: input.spaceName === undefined ? 'Family' : input.spaceName,
    payload: input.payload ?? { postId: 'post-1', commentId: 'c-1', spaceName: 'Family', commenterName: 'Alex', excerpt: 'Nice photo' },
    createdAt: input.createdAt ?? new Date(Date.now() - counter * 60_000).toISOString(),
    readAt: input.readAt ?? null,
  }
}

export function unreadOf(mock: NotificationsMock): number {
  return mock.items.filter((item) => !item.readAt).length
}

function problem(route: Route, status: number) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ status, code: 'not_found' }) })
}

export async function mockNotifications(page: Page, seed: MockNotification[] = []): Promise<NotificationsMock> {
  const mock: NotificationsMock = {
    items: [...seed],
    calls: [],
    countRequests: 0,
    failNextRead: false,
    failNextReadAll: false,
    failNextDismiss: false,
    failList: false,
  }

  await page.route('**/api/notifications**', (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const path = url.pathname.replace(/^\/api\/notifications\/?/, '')
    const parts = path ? path.split('/') : []
    mock.calls.push({ method, path, query: url.search })

    if (parts[0] === 'unread-count' && method === 'GET') {
      mock.countRequests += 1
      return route.fulfill({ json: { count: unreadOf(mock) } })
    }

    if (parts[0] === 'read-all' && method === 'POST') {
      if (mock.failNextReadAll) {
        mock.failNextReadAll = false
        return problem(route, 500)
      }
      const now = new Date().toISOString()
      for (const item of mock.items) item.readAt ??= now
      return route.fulfill({ status: 204 })
    }

    if (parts.length === 0 && method === 'GET') {
      if (mock.failList) return problem(route, 500)
      const limit = Math.min(50, Number(url.searchParams.get('limit') ?? 20) || 20)
      const cursor = url.searchParams.get('cursor')
      const unreadOnly = url.searchParams.get('unread') === 'true'
      const sorted = mock.items
        .filter((item) => !unreadOnly || !item.readAt)
        .sort((a, b) => b.createdAt.localeCompare(a.createdAt) || b.id.localeCompare(a.id))
      const start = cursor ? sorted.findIndex((item) => item.id === cursor) + 1 : 0
      const slice = sorted.slice(start, start + limit)
      const hasMore = start + limit < sorted.length
      return route.fulfill({ json: { items: slice, nextCursor: hasMore ? slice[slice.length - 1]!.id : null } })
    }

    const item = mock.items.find((existing) => existing.id === parts[0])
    if (!item) return problem(route, 404)

    if (parts[1] === 'read' && method === 'POST') {
      if (mock.failNextRead) {
        mock.failNextRead = false
        return problem(route, 500)
      }
      item.readAt ??= new Date().toISOString()
      return route.fulfill({ status: 204 })
    }

    if (parts.length === 1 && method === 'DELETE') {
      if (mock.failNextDismiss) {
        mock.failNextDismiss = false
        return problem(route, 500)
      }
      mock.items = mock.items.filter((existing) => existing.id !== item.id)
      return route.fulfill({ status: 204 })
    }

    return route.fallback()
  })

  return mock
}

export function seedMany(count: number, spaceId = 'space-1'): MockNotification[] {
  return Array.from({ length: count }, (_, index) => makeNotification({
    id: `bulk-${String(index).padStart(3, '0')}`,
    spaceId,
    payload: { postId: `p-${index}`, commentId: `c-${index}`, spaceName: 'Family', commenterName: 'Alex', excerpt: `Comment number ${index}` },
    createdAt: new Date(Date.now() - (index + 1) * 60_000).toISOString(),
  }))
}
