export const calendarProviders = ['google', 'microsoft'] as const
export type CalendarProvider = (typeof calendarProviders)[number]

export type CalendarConnectionStatus = 'active' | 'needs_reauth' | 'error'

export interface CalendarProviderInfo {
  provider: CalendarProvider
  available: boolean
}

export interface CalendarConnection {
  id: string
  provider: CalendarProvider
  accountEmail: string
  status: CalendarConnectionStatus
  lastSyncAt: string | null
  lastError: string | null
  syncEvents: boolean
  syncDates: boolean
  showBusy: boolean
}

export interface CalendarConnectionsResponse {
  providers: CalendarProviderInfo[]
  connections: CalendarConnection[]
}

export interface CalendarConnectionSettings {
  syncEvents: boolean
  syncDates: boolean
  showBusy: boolean
}

export interface BusyInterval {
  start: string
  end: string
}

export function isCalendarProvider(value: unknown): value is CalendarProvider {
  return typeof value === 'string' && (calendarProviders as readonly string[]).includes(value)
}

export function normalizeConnections(raw: Partial<CalendarConnectionsResponse> | null | undefined): CalendarConnectionsResponse {
  const providers = (raw?.providers ?? []).filter((entry) => isCalendarProvider(entry?.provider))
  const connections = (raw?.connections ?? []).filter((entry) => isCalendarProvider(entry?.provider))
  return { providers, connections }
}

/** Providers the user can still connect: configured on the server and not yet connected. */
export function connectableProviders(data: CalendarConnectionsResponse): CalendarProvider[] {
  const connected = new Set(data.connections.map((connection) => connection.provider))
  return calendarProviders.filter((provider) => data.providers.some((entry) => entry.provider === provider && entry.available) && !connected.has(provider))
}

export function needsReauth(connection: Pick<CalendarConnection, 'status'>): boolean {
  return connection.status === 'needs_reauth'
}

export function pickSettings(connection: CalendarConnectionSettings): CalendarConnectionSettings {
  return { syncEvents: connection.syncEvents, syncDates: connection.syncDates, showBusy: connection.showBusy }
}

export type CalendarReturn = 'connected' | 'error'

export function parseCalendarReturn(value: unknown): CalendarReturn | null {
  const first = Array.isArray(value) ? value[0] : value
  return first === 'connected' || first === 'error' ? first : null
}

/** Busy blocks that overlap [startMs, endMs); an instant event (no end) is treated as a point. */
export function overlappingBusy(intervals: readonly BusyInterval[], startMs: number, endMs: number | null): BusyInterval[] {
  if (Number.isNaN(startMs)) return []
  const end = endMs === null || Number.isNaN(endMs) || endMs <= startMs ? startMs + 1 : endMs
  return intervals.filter((interval) => {
    const from = Date.parse(interval.start)
    const to = Date.parse(interval.end)
    return !Number.isNaN(from) && !Number.isNaN(to) && from < end && to > startMs
  })
}
