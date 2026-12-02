import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie } from './mockFeed'

/* Stateful fake of the Restaurants API (see the Trips contract). */

export interface StoredRestaurant {
  id: string
  name: string
  cuisine: string | null
  city: string | null
  url: string | null
  notes: string | null
  priceLevel: number | null
  status: 'Wishlist' | 'Visited'
  visitedOn: string | null
  rating: number | null
  favorites: Set<string>
  createdBy: typeof jamie
}

export interface RestaurantsMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  restaurants: StoredRestaurant[]
  calls: { method: string, path: string, body: unknown, query: string }[]
  failNextList: number
  randomEmpty: boolean
  forceError: { match: RegExp, status: number, code?: string } | null
}

let counter = 0

export function newRestaurantsMock(myRole: RestaurantsMock['myRole'] = 'Member', spaceId = 's1'): RestaurantsMock {
  return { spaceId, myRole, restaurants: [], calls: [], failNextList: 0, randomEmpty: false, forceError: null }
}

export function seedRestaurant(mock: RestaurantsMock, input: Partial<StoredRestaurant> = {}): StoredRestaurant {
  const restaurant: StoredRestaurant = {
    id: input.id ?? `rest-${++counter}`,
    name: input.name ?? 'Trattoria Roma',
    cuisine: input.cuisine ?? null,
    city: input.city ?? null,
    url: input.url ?? null,
    notes: input.notes ?? null,
    priceLevel: input.priceLevel ?? null,
    status: input.status ?? 'Wishlist',
    visitedOn: input.visitedOn ?? null,
    rating: input.rating ?? null,
    favorites: input.favorites ?? new Set(),
    createdBy: input.createdBy ?? jamie,
  }
  mock.restaurants.push(restaurant)
  return restaurant
}

function view(mock: RestaurantsMock, item: StoredRestaurant) {
  return {
    id: item.id,
    spaceId: mock.spaceId,
    tripId: null,
    name: item.name,
    cuisine: item.cuisine,
    city: item.city,
    url: item.url,
    notes: item.notes,
    priceLevel: item.priceLevel,
    status: item.status,
    visitedOn: item.visitedOn,
    rating: item.rating,
    favoriteCount: item.favorites.size,
    favoritedByMe: item.favorites.has(profile.id),
    createdBy: { userId: item.createdBy.userId, displayName: item.createdBy.displayName, hasAvatar: false, isFormerMember: false },
    createdAt: '2026-07-01T10:00:00Z',
  }
}

const problem = (route: Route, status: number, code?: string, errors?: Record<string, string[]>) =>
  route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })

export async function mockRestaurantsApi(page: Page, mock: RestaurantsMock): Promise<RestaurantsMock> {
  await page.route(/\/api\/spaces\/[^/]+\/restaurants(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , id, action] = parts
    const body = request.postData() ? (request.postDataJSON() as Record<string, unknown>) : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) return problem(route, mock.forceError.status, mock.forceError.code)

    if (!id) {
      if (method === 'GET') {
        if (mock.failNextList > 0) {
          mock.failNextList -= 1
          return problem(route, 500)
        }
        const status = url.searchParams.get('status')
        const search = (url.searchParams.get('search') ?? '').toLowerCase()
        const city = (url.searchParams.get('city') ?? '').toLowerCase()
        const favorites = url.searchParams.get('favorites') === 'true'
        const items = mock.restaurants.filter((item) => (!status || item.status === status)
          && (!search || `${item.name} ${item.cuisine ?? ''} ${item.city ?? ''}`.toLowerCase().includes(search))
          && (!city || (item.city ?? '').toLowerCase() === city)
          && (!favorites || item.favorites.has(profile.id)))
        return route.fulfill({ json: { items: items.map((item) => view(mock, item)), nextCursor: null } })
      }
      const name = String(body?.name ?? '').trim()
      if (!name || name.length > 100) return problem(route, 400, 'validation_failed', { name: ['The name must be 1 to 100 characters.'] })
      if (mock.restaurants.length >= 200) return problem(route, 409, 'limit_reached')
      const created = seedRestaurant(mock, { id: `rest-new-${++counter}`, name, cuisine: (body?.cuisine as string) ?? null, city: (body?.city as string) ?? null, url: (body?.url as string) ?? null, notes: (body?.notes as string) ?? null, priceLevel: (body?.priceLevel as number) ?? null })
      return route.fulfill({ status: 201, json: view(mock, created) })
    }

    if (id === 'random' && method === 'GET') {
      const pool = mock.restaurants.filter((item) => item.status === 'Wishlist')
      if (mock.randomEmpty || !pool.length) return route.fulfill({ status: 204 })
      return route.fulfill({ json: view(mock, pool[0]!) })
    }

    const item = mock.restaurants.find((entry) => entry.id === id)
    if (!item) return problem(route, 404, 'not_found')

    if (action === 'favorite') {
      if (method === 'PUT') item.favorites.add(profile.id)
      else item.favorites.delete(profile.id)
      return route.fulfill({ json: view(mock, item) })
    }
    if (action === 'visited' && method === 'PUT') {
      item.status = 'Visited'
      item.visitedOn = String(body?.visitedOn)
      item.rating = (body?.rating as number | null) ?? null
      return route.fulfill({ json: view(mock, item) })
    }
    if (method === 'PUT') {
      Object.assign(item, { name: String(body?.name ?? item.name).trim(), cuisine: body?.cuisine ?? null, city: body?.city ?? null, url: body?.url ?? null, notes: body?.notes ?? null, priceLevel: body?.priceLevel ?? null })
      return route.fulfill({ json: view(mock, item) })
    }
    if (method === 'DELETE') {
      mock.restaurants = mock.restaurants.filter((entry) => entry !== item)
      return route.fulfill({ status: 204 })
    }
    return problem(route, 405)
  })
  return mock
}

export { alex, jamie }
