import type { Page } from '~/utils/feed'
import type { Booking, BudgetSummary, ItineraryDay, ItineraryItem, PackingTemplate, Trip, TripBody } from '~/utils/trips'
import type { SpaceMember } from '~/utils/spaces'

export function useTripsApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/trips`
  const trip = (id: string) => `${base}/${encodeURIComponent(id)}`
  const itinerary = (id: string) => `${trip(id)}/itinerary`
  const bookings = (id: string) => `${trip(id)}/bookings`

  return {
    list: (options: { status?: string | null, cursor?: string | null, limit?: number } = {}) => {
      const params = new URLSearchParams()
      if (options.status) params.set('status', options.status)
      if (options.cursor) params.set('cursor', options.cursor)
      params.set('limit', String(options.limit ?? 50))
      return api.get<Page<Trip>>(`${base}?${params.toString()}`)
    },
    get: (id: string) => api.get<Trip>(trip(id)),
    create: (body: TripBody) => api.post<Trip>(base, { ...body }),
    update: (id: string, body: TripBody) => api.put<Trip>(trip(id), { ...body }),
    remove: (id: string) => api.del<void>(trip(id)),
    cancel: (id: string) => api.post<Trip>(`${trip(id)}/cancel`),
    join: (id: string, userId: string) => api.put<Trip | null>(`${trip(id)}/participants/${encodeURIComponent(userId)}`),
    leave: (id: string, userId: string) => api.del<Trip | null>(`${trip(id)}/participants/${encodeURIComponent(userId)}`),
    members: () => api.get<SpaceMember[]>(`/api/spaces/${encodeURIComponent(spaceId)}/members`),

    itinerary: (id: string) => api.get<{ days: ItineraryDay[] }>(itinerary(id)),
    addItem: (id: string, body: Record<string, unknown>) => api.post<ItineraryItem>(itinerary(id), body),
    updateItem: (id: string, itemId: string, body: Record<string, unknown>) => api.put<ItineraryItem>(`${itinerary(id)}/${encodeURIComponent(itemId)}`, body),
    removeItem: (id: string, itemId: string) => api.del<void>(`${itinerary(id)}/${encodeURIComponent(itemId)}`),
    reorder: (id: string, day: string, itemIds: string[]) => api.post<unknown>(`${itinerary(id)}/reorder`, { day, itemIds }),

    bookings: (id: string) => api.get<Booking[] | { items: Booking[] }>(bookings(id)),
    addBooking: (id: string, body: Record<string, unknown>) => api.post<Booking>(bookings(id), body),
    updateBooking: (id: string, bookingId: string, body: Record<string, unknown>) => api.put<Booking>(`${bookings(id)}/${encodeURIComponent(bookingId)}`, body),
    removeBooking: (id: string, bookingId: string) => api.del<void>(`${bookings(id)}/${encodeURIComponent(bookingId)}`),
    shareExpense: (id: string, bookingId: string, splitAmong?: string[]) =>
      api.post<Booking | null>(`${bookings(id)}/${encodeURIComponent(bookingId)}/share-expense`, splitAmong ? { splitAmong } : {}),
    budget: (id: string) => api.get<BudgetSummary>(`${trip(id)}/budget`),

    packing: (id: string) => api.get<unknown>(`${trip(id)}/packing`),
    addPacking: (id: string, title: string) => api.post<unknown>(`${trip(id)}/packing`, { title }),
    packingFromTemplate: (id: string, template: PackingTemplate) => api.post<unknown>(`${trip(id)}/packing/from-template`, { template }),
  }
}
