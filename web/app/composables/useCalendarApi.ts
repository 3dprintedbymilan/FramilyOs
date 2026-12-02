import type { CalendarFeed, CalendarItem, CalendarResponse, ImportantDate, ImportantDateBody } from '~/utils/calendar'
import { normalizeCalendar, normalizeDates } from '~/utils/calendar'
import type { AccountCalendar, BusyInterval, CalendarConnection, CalendarConnectionSettings, CalendarConnectionsResponse, CalendarProvider } from '~/utils/calendarSync'
import { normalizeAccountCalendars, normalizeConnections, connectionWithDefaults } from '~/utils/calendarSync'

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

export function useCalendarSyncApi() {
  const api = useApi()
  const base = '/api/calendar/connections'
  const one = (id: string) => `${base}/${encodeURIComponent(id)}`

  return {
    list: async (): Promise<CalendarConnectionsResponse> => normalizeConnections(await api.get<CalendarConnectionsResponse>(base)),
    start: (provider: CalendarProvider) => api.post<{ authorizeUrl: string }>(`${base}/${encodeURIComponent(provider)}/start`),
    update: (id: string, settings: CalendarConnectionSettings) => api.put<CalendarConnection>(one(id), { ...settings }),
    remove: (id: string) => api.del<void>(one(id)),
    calendars: async (id: string): Promise<AccountCalendar[]> => normalizeAccountCalendars(await api.get<AccountCalendar[] | { items: AccountCalendar[] }>(`${one(id)}/calendars`)),
    connectIcloud: async (appleId: string, appPassword: string): Promise<CalendarConnection> => connectionWithDefaults(await api.post<CalendarConnection>(`${base}/icloud`, { appleId, appPassword })),
    connectIcs: async (url: string, name: string): Promise<CalendarConnection> => connectionWithDefaults(await api.post<CalendarConnection>(`${base}/ics`, { url, name })),
    syncNow: (id: string) => api.post<void>(`${one(id)}/sync`),
  }
}

export function useCalendarBusyApi() {
  const api = useApi()

  return {
    range: async (from: string, to: string): Promise<BusyInterval[]> => {
      const params = new URLSearchParams({ from, to })
      const response = await api.get<{ items?: BusyInterval[] }>(`/api/me/calendar/busy?${params.toString()}`)
      return response?.items ?? []
    },
  }
}
