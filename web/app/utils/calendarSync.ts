export const calendarProviders = ['google', 'microsoft', 'icloud', 'ics'] as const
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
  /** null means the dedicated Framily calendar. */
  targetCalendarId?: string | null
  targetCalendarName?: string | null
  importCalendarIds?: string[]
  importEvents?: boolean
}

export interface CalendarConnectionsResponse {
  providers: CalendarProviderInfo[]
  connections: CalendarConnection[]
}

export interface CalendarConnectionSettings {
  syncEvents: boolean
  syncDates: boolean
  showBusy: boolean
  targetCalendarId: string | null
  importCalendarIds: string[]
  importEvents: boolean
}

export interface AccountCalendar {
  id: string
  name: string
  primary: boolean
  writable: boolean
  color: string | null
}

export interface BusyInterval {
  start: string
  end: string
}

export const maxIcsNameLength = 80
export const maxIcsUrlLength = 2000

export function isCalendarProvider(value: unknown): value is CalendarProvider {
  return typeof value === 'string' && (calendarProviders as readonly string[]).includes(value)
}

export function connectionWithDefaults(connection: CalendarConnection): CalendarConnection {
  return {
    ...connection,
    targetCalendarId: connection.targetCalendarId ?? null,
    targetCalendarName: connection.targetCalendarName ?? null,
    importCalendarIds: connection.importCalendarIds ?? [],
    importEvents: connection.importEvents ?? false,
  }
}

export function normalizeConnections(raw: Partial<CalendarConnectionsResponse> | null | undefined): CalendarConnectionsResponse {
  const providers = (raw?.providers ?? []).filter((entry) => isCalendarProvider(entry?.provider))
  const connections = (raw?.connections ?? []).filter((entry) => isCalendarProvider(entry?.provider)).map(connectionWithDefaults)
  return { providers, connections }
}

/** iCloud (app password) and calendar links work with what the user types in, so they are offered unless the server says no. */
export function isCredentialProvider(provider: CalendarProvider): boolean {
  return provider === 'icloud' || provider === 'ics'
}

/** Providers the user can still add: Google, Outlook and iCloud once each, calendar links as many as they like. */
export function connectableProviders(data: CalendarConnectionsResponse): CalendarProvider[] {
  const connected = new Set(data.connections.map((connection) => connection.provider))
  return calendarProviders.filter((provider) => {
    const entry = data.providers.find((candidate) => candidate.provider === provider)
    const available = isCredentialProvider(provider) ? entry?.available !== false : !!entry?.available
    return available && (provider === 'ics' || !connected.has(provider))
  })
}

/** A calendar link is read-only: nothing is written there and there is no calendar to choose. */
export function canWriteTo(provider: CalendarProvider): boolean {
  return provider !== 'ics'
}

export function needsReauth(connection: Pick<CalendarConnection, 'status'>): boolean {
  return connection.status === 'needs_reauth'
}

type SettingsSource = Pick<CalendarConnectionSettings, 'syncEvents' | 'syncDates' | 'showBusy'> & Partial<CalendarConnectionSettings>

export function pickSettings(connection: SettingsSource): CalendarConnectionSettings {
  const importCalendarIds = [...(connection.importCalendarIds ?? [])]
  return {
    syncEvents: connection.syncEvents,
    syncDates: connection.syncDates,
    showBusy: connection.showBusy,
    targetCalendarId: connection.targetCalendarId ?? null,
    importCalendarIds,
    importEvents: connection.importEvents ?? importCalendarIds.length > 0,
  }
}

export function normalizeAccountCalendars(raw: AccountCalendar[] | { items?: AccountCalendar[] } | null | undefined): AccountCalendar[] {
  const list = Array.isArray(raw) ? raw : (raw?.items ?? [])
  return list
    .filter((entry) => entry && typeof entry.id === 'string' && entry.id !== '')
    .map((entry) => ({
      id: entry.id,
      name: entry.name || entry.id,
      primary: !!entry.primary,
      writable: !!entry.writable,
      color: /^#[0-9a-f]{3,8}$/i.test(entry.color ?? '') ? entry.color : null,
    }))
}

/** Radio value for the dedicated Framily calendar. */
export const dedicatedChoice = ''

export function targetChoice(connection: { targetCalendarId?: string | null }): string {
  return connection.targetCalendarId ?? dedicatedChoice
}

export function chooserSettings(base: CalendarConnectionSettings, target: string, imports: readonly string[]): CalendarConnectionSettings {
  return { ...base, targetCalendarId: target === dedicatedChoice ? null : target, importCalendarIds: [...imports], importEvents: imports.length > 0 }
}

export function toggleId(ids: readonly string[], id: string, on: boolean): string[] {
  const rest = ids.filter((entry) => entry !== id)
  return on ? [...rest, id] : rest
}

/** Primary calendar first, then by name. */
export function sortCalendars(calendars: readonly AccountCalendar[]): AccountCalendar[] {
  return [...calendars].sort((a, b) => Number(b.primary) - Number(a.primary) || a.name.localeCompare(b.name))
}

export type FieldIssue = 'required' | 'notHttps' | 'invalid' | 'tooLong'

export function normalizeIcsUrl(value: string): string {
  const trimmed = value.trim()
  return /^webcal:\/\//i.test(trimmed) ? `https://${trimmed.slice(9)}` : trimmed
}

export function validateIcs(url: string, name: string): { url?: FieldIssue, name?: FieldIssue } {
  const issues: { url?: FieldIssue, name?: FieldIssue } = {}
  const trimmed = url.trim()
  if (!trimmed) issues.url = 'required'
  else if (trimmed.length > maxIcsUrlLength) issues.url = 'tooLong'
  else if (/^http:\/\//i.test(trimmed)) issues.url = 'notHttps'
  else {
    try {
      const parsed = new URL(normalizeIcsUrl(trimmed))
      if (parsed.protocol !== 'https:' || !parsed.hostname) issues.url = 'invalid'
    }
    catch {
      issues.url = 'invalid'
    }
  }
  const label = name.trim()
  if (!label) issues.name = 'required'
  else if (Array.from(label).length > maxIcsNameLength) issues.name = 'tooLong'
  return issues
}

export function validateIcloud(appleId: string, appPassword: string): { appleId?: FieldIssue, appPassword?: FieldIssue } {
  const issues: { appleId?: FieldIssue, appPassword?: FieldIssue } = {}
  const id = appleId.trim()
  if (!id) issues.appleId = 'required'
  else if (!/^\S+@\S+\.\S+$/.test(id)) issues.appleId = 'invalid'
  if (!appPassword.trim()) issues.appPassword = 'required'
  return issues
}

export type CalendarReturn = 'connected' | 'error'

export function parseCalendarReturn(value: unknown): CalendarReturn | null {
  const first = Array.isArray(value) ? value[0] : value
  return first === 'connected' || first === 'error' ? first : null
}

/** Connection to set up right after an OAuth return: the newest one that has never synced and has a calendar to choose. */
export function connectionToSetUp(connections: readonly CalendarConnection[]): CalendarConnection | null {
  return connections.find((connection) => canWriteTo(connection.provider) && connection.status === 'active' && !connection.lastSyncAt) ?? null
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
