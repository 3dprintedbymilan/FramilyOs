export const prefCategories = ['events', 'social', 'money', 'polls', 'memories', 'dates', 'system'] as const
export const prefChannels = ['inApp', 'email', 'push'] as const

export type PrefCategory = (typeof prefCategories)[number]
export type PrefChannel = (typeof prefChannels)[number]
export type ChannelFlags = Record<PrefChannel, boolean>

export interface QuietHours {
  enabled: boolean
  start: string
  end: string
  timeZone: string
}

export interface NotificationPreferences {
  categories: Record<PrefCategory, ChannelFlags>
  mutedSpaceIds: string[]
  quietHours: QuietHours
  pushAvailable: boolean
}

export interface QuietHoursErrors {
  start?: 'invalid'
  end?: 'invalid' | 'same'
  timeZone?: 'invalid'
}

const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/

export function browserTimeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
  }
  catch {
    return 'UTC'
  }
}

export function defaultPreferences(timeZone = 'UTC'): NotificationPreferences {
  const categories = {} as Record<PrefCategory, ChannelFlags>
  for (const category of prefCategories) categories[category] = { inApp: true, email: true, push: false }
  return {
    categories,
    mutedSpaceIds: [],
    quietHours: { enabled: false, start: '22:00', end: '07:00', timeZone },
    pushAvailable: false,
  }
}

export function normalizePreferences(raw: Partial<NotificationPreferences> | null | undefined, timeZone = browserTimeZone()): NotificationPreferences {
  const base = defaultPreferences(timeZone)
  for (const category of prefCategories) {
    const source = raw?.categories?.[category]
    base.categories[category] = {
      inApp: category === 'system' ? true : source?.inApp ?? base.categories[category].inApp,
      email: source?.email ?? base.categories[category].email,
      push: source?.push ?? base.categories[category].push,
    }
  }
  const quiet = raw?.quietHours
  base.quietHours = {
    enabled: quiet?.enabled ?? false,
    start: quiet?.start || base.quietHours.start,
    end: quiet?.end || base.quietHours.end,
    timeZone: quiet?.timeZone || timeZone,
  }
  base.mutedSpaceIds = Array.isArray(raw?.mutedSpaceIds) ? [...raw.mutedSpaceIds] : []
  base.pushAvailable = raw?.pushAvailable === true
  return base
}

export function clonePreferences(prefs: NotificationPreferences): NotificationPreferences {
  return JSON.parse(JSON.stringify(prefs)) as NotificationPreferences
}

export function isLocked(category: PrefCategory, channel: PrefChannel): boolean {
  return category === 'system' && channel === 'inApp'
}

export function samePreferences(a: NotificationPreferences, b: NotificationPreferences): boolean {
  const left = { ...a, mutedSpaceIds: [...a.mutedSpaceIds].sort() }
  const right = { ...b, mutedSpaceIds: [...b.mutedSpaceIds].sort() }
  return JSON.stringify(left) === JSON.stringify(right)
}

export function isValidTimeZone(zone: string): boolean {
  try {
    new Intl.DateTimeFormat('en', { timeZone: zone })
    return zone.length > 0
  }
  catch {
    return false
  }
}

export function validateQuietHours(quiet: QuietHours): QuietHoursErrors {
  const errors: QuietHoursErrors = {}
  if (!quiet.enabled) return errors
  if (!timePattern.test(quiet.start)) errors.start = 'invalid'
  if (!timePattern.test(quiet.end)) errors.end = 'invalid'
  else if (!errors.start && quiet.start === quiet.end) errors.end = 'same'
  if (!isValidTimeZone(quiet.timeZone)) errors.timeZone = 'invalid'
  return errors
}

export function toPreferencesBody(prefs: NotificationPreferences): Record<string, unknown> {
  return {
    categories: prefs.categories,
    mutedSpaceIds: prefs.mutedSpaceIds,
    quietHours: prefs.quietHours,
  }
}

export function toggleMuted(ids: string[], spaceId: string, muted: boolean): string[] {
  const rest = ids.filter((id) => id !== spaceId)
  return muted ? [...rest, spaceId] : rest
}

const fallbackZones = ['UTC', 'Europe/Brussels', 'Europe/Amsterdam', 'Europe/London', 'Europe/Paris', 'Europe/Berlin', 'America/New_York', 'America/Los_Angeles']

export function timeZoneOptions(current: string): string[] {
  let zones: string[] = fallbackZones
  try {
    const supported = (Intl as unknown as { supportedValuesOf?: (key: string) => string[] }).supportedValuesOf?.('timeZone')
    if (supported?.length) zones = supported.includes('UTC') ? supported : ['UTC', ...supported]
  }
  catch {
    zones = fallbackZones
  }
  return current && !zones.includes(current) ? [current, ...zones] : zones
}
