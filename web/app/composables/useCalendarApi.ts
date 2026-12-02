import type { CalendarFeed, CalendarItem, CalendarResponse, ImportantDate, ImportantDateBody } from '~/utils/calendar'
import { normalizeCalendar, normalizeDates } from '~/utils/calendar'

export function useCalendarApi(spaceId?: string) {
  const api = useApi()
  const path = spaceId ? `/api/spaces/${encodeURIComponent(spaceId)}/calendar` : '/api/me/calendar'

  return {
    range: async (from: string, to: string): Promise<CalendarItem[]> => {
      const params = new URLSearchParams({ from, to })
      return normalizeCalendar(await api.get<CalendarResponse>(`${path}?${params.toString()}`))
    },
  }
}

export function useImportantDatesApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/important-dates`
  const one = (id: string) => `${base}/${encodeURIComponent(id)}`

  return {
    list: async (): Promise<ImportantDate[]> => normalizeDates(await api.get<ImportantDate[] | { items: ImportantDate[] }>(base)),
    create: (body: ImportantDateBody) => api.post<ImportantDate>(base, { ...body }),
    update: (id: string, body: ImportantDateBody) => api.put<ImportantDate>(one(id), { ...body }),
    remove: (id: string) => api.del<void>(one(id)),
  }
}

export function useCalendarFeedApi() {
  const api = useApi()
  const base = '/api/me/calendar-feed'

  return {
    get: () => api.get<CalendarFeed>(base),
    create: () => api.post<CalendarFeed>(base),
    revoke: () => api.del<void>(base),
  }
}
