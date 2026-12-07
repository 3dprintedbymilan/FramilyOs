import type { Page } from '~/utils/feed'
import type { Restaurant, RestaurantFilters } from '~/utils/restaurants'
import { restaurantQuery } from '~/utils/restaurants'

export function useRestaurantsApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/restaurants`
  const one = (id: string) => `${base}/${encodeURIComponent(id)}`

  return {
    list: (filters: RestaurantFilters, cursor: string | null = null) => api.get<Page<Restaurant>>(`${base}?${restaurantQuery(filters, cursor)}`),
    create: (body: Record<string, unknown>) => api.post<Restaurant>(base, body),
    update: (id: string, body: Record<string, unknown>) => api.put<Restaurant>(one(id), body),
    remove: (id: string) => api.del<void>(one(id)),
    markVisited: (id: string, body: { visitedOn: string, rating: number | null }) => api.put<Restaurant>(`${one(id)}/visited`, { ...body }),
    favorite: (id: string) => api.put<Restaurant | null>(`${one(id)}/favorite`),
    unfavorite: (id: string) => api.del<Restaurant | null>(`${one(id)}/favorite`),
    random: () => api.get<Restaurant | null>(`${base}/random`),
  }
}
