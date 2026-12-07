import type { FeedAuthor } from './feed'
import type { RsvpStatus } from './events'
import { addDays, compareKeys, dayKeyOf, eventDayKeys, localTimeZone } from './events'

export const calendarItemTypes = ['event', 'birthday', 'important_date', 'list_item', 'trip', 'trip_item', 'festival', 'external'] as const
export type CalendarItemType = (typeof calendarItemTypes)[number]

export const dateKinds = ['Anniversary', 'Milestone', 'Custom'] as const
export type DateKind = (typeof dateKinds)[number]

export const remindOptions = [0, 1, 7] as const
export type RemindDays = (typeof remindOptions)[number]

export const maxDateTitleLength = 80
export const maxDateNotesLength = 300
export const maxCalendarRangeDays = 93

export interface CalendarItem {
  type: CalendarItemType
  id: string
  spaceId: string
  spaceName?: string | null
  connectionId?: string | null
  calendarName?: string | null
  location?: string | null
  title: string
  start: string
  end: string | null
  allDay: boolean
  timeZone: string | null
  myRsvp: RsvpStatus | null
  turning: number | null
  kind: DateKind | null
  userId: string | null
  listId?: string | null
  tripId?: string | null
}

export interface CalendarResponse {
  items: CalendarItem[]
}

export interface ImportantDate {
  id: string
  spaceId: string
  title: string
  date: string
  kind: DateKind
  repeatsYearly: boolean
  remindDaysBefore: RemindDays
  notes: string | null
  createdBy: FeedAuthor
  createdAt: string
  canManage: boolean
}

export interface ImportantDateBody {
  title: string
  date: string
  kind: DateKind
  repeatsYearly: boolean
  remindDaysBefore: RemindDays
  notes: string | null
}

export interface CalendarFeed {
  url: string | null
  enabled: boolean
}

export interface CalendarFilters {
  types: Record<CalendarItemType, boolean>
  spaceId: string
}

export function defaultFilters(): CalendarFilters {
  return { types: { event: true, birthday: true, important_date: true, list_item: true, trip: true, trip_item: true, festival: true, external: true }, spaceId: '' }
}

export function hasActiveCalendarFilters(filters: CalendarFilters): boolean {
  return !!filters.spaceId || calendarItemTypes.some((type) => !filters.types[type])
}

export function applyFilters(items: readonly CalendarItem[], filters: CalendarFilters): CalendarItem[] {
  return items.filter((item) => filters.types[item.type] && (!filters.spaceId || (item.type !== 'external' && item.spaceId === filters.spaceId)))
}

export const calendarIconPaths: Record<CalendarItemType, string> = {
  event: 'M5 5h14v15H5zM5 9h14M9 3v4M15 3v4',
  birthday: 'M4 20h16M5 20v-6h14v6M5 14c2 0 2-2 3.5-2s1.5 2 3.5 2 2-2 3.5-2 1.5 2 3.5 2M12 11V8M12 6.5V6',
  external: 'M6 11V8a6 6 0 0112 0v3M5 11h14v9H5zM12 14.5v2.5',
  important_date: 'M12 20s-7-4.4-7-10a4 4 0 017-2.5A4 4 0 0119 10c0 5.6-7 10-7 10z',
  list_item: 'M9 6h11M9 12h11M9 18h11M4 6l1 1 2-2M4 12l1 1 2-2M4 18l1 1 2-2',
  trip: 'M3 12l18-8-6 17-3-7z',
  trip_item: 'M12 21s-6-5.5-6-11a6 6 0 0112 0c0 5.5-6 11-6 11zM12 12a2 2 0 100-4 2 2 0 000 4z',
  festival: 'M4 20V6l8-3 8 3v14M4 20h16M9 20v-5h6v5M8 10h.01M12 10h.01M16 10h.01',
}

export function calendarRangeKeys(firstKey: string, lastKey: string): { from: string, to: string } {
  return { from: addDays(firstKey, -1), to: addDays(lastKey, 1) }
}

/** All-day external items are calendar dates (end exclusive), read as UTC dates; timed ones are instants shown in the viewer's zone. */
export function externalWhen(item: Pick<CalendarItem, 'start' | 'end' | 'allDay'>): { startsAt: string, endsAt: string | null, timeZone: string, allDay: boolean } {
  return { startsAt: item.start, endsAt: item.end, timeZone: item.allDay ? 'UTC' : localTimeZone(), allDay: item.allDay }
}

/** Date keys of an all-day span whose end is exclusive (trips, festivals); a missing or earlier end means one day. */
export function dateSpanKeys(start: string, end: string | null): string[] {
  const first = start.slice(0, 10)
  const stop = end ? end.slice(0, 10) : null
  const keys = [first]
  if (!stop) return keys
  let current = addDays(first, 1)
  while (compareKeys(current, stop) < 0 && keys.length < 62) {
    keys.push(current)
    current = addDays(current, 1)
  }
  return keys
}

export function itemDayKeys(item: Pick<CalendarItem, 'type' | 'start' | 'end' | 'timeZone' | 'allDay'>): string[] {
  if (item.type === 'external') return eventDayKeys(externalWhen(item))
  if (item.type === 'trip' || item.type === 'festival') return dateSpanKeys(item.start, item.end)
  if (item.type === 'trip_item') return [item.allDay ? item.start.slice(0, 10) : dayKeyOf(Date.parse(item.start), localTimeZone())]
  if (item.type !== 'event') return [item.start.slice(0, 10)]
  return eventDayKeys({ startsAt: item.start, endsAt: item.end, timeZone: item.timeZone ?? localTimeZone(), allDay: item.allDay })
}

function sortWeight(item: CalendarItem): number {
  return item.type === 'event' || item.type === 'external' || item.type === 'trip_item' ? 1 : 0
}

export function groupItemsByDay(items: readonly CalendarItem[]): Map<string, CalendarItem[]> {
  const grouped = new Map<string, CalendarItem[]>()
  for (const item of items) {
    for (const key of itemDayKeys(item)) {
      const list = grouped.get(key) ?? []
      list.push(item)
      grouped.set(key, list)
    }
  }
  for (const list of grouped.values()) {
    list.sort((a, b) => sortWeight(a) - sortWeight(b) || a.start.localeCompare(b.start) || a.title.localeCompare(b.title))
  }
  return grouped
}

export function sortedDayKeys(grouped: Map<string, CalendarItem[]>): string[] {
  return [...grouped.keys()].sort(compareKeys)
}

export function calendarItemLink(item: Pick<CalendarItem, 'type' | 'id' | 'spaceId'> & { listId?: string | null, tripId?: string | null }): string {
  if (item.type === 'external') return '/calendar'
  const base = `/spaces/${encodeURIComponent(item.spaceId)}`
  if (item.type === 'event') return `${base}/events/${encodeURIComponent(item.id)}`
  if (item.type === 'list_item') return item.listId ? `${base}/lists/${encodeURIComponent(item.listId)}` : `${base}/lists`
  if (item.type === 'trip') return `${base}/trips/${encodeURIComponent(item.id)}`
  if (item.type === 'trip_item') return item.tripId ? `${base}/trips/${encodeURIComponent(item.tripId)}?tab=itinerary` : `${base}/trips`
  if (item.type === 'festival') return `${base}/festivals/${encodeURIComponent(item.id)}`
  if (item.type === 'birthday') return `${base}/members`
  return `${base}/dates`
}

export function calendarItemKey(item: Pick<CalendarItem, 'type' | 'id' | 'start'>): string {
  return `${item.type}:${item.id}:${item.start}`
}

export function normalizeCalendar(response: CalendarResponse | CalendarItem[] | null | undefined): CalendarItem[] {
  if (!response) return []
  return Array.isArray(response) ? response : (response.items ?? [])
}

export function normalizeDates(response: ImportantDate[] | { items: ImportantDate[] } | null | undefined): ImportantDate[] {
  if (!response) return []
  return Array.isArray(response) ? response : (response.items ?? [])
}

/* ---------- important date form ---------- */

export interface DateFormState {
  title: string
  date: string
  kind: DateKind
  repeatsYearly: boolean
  remindDaysBefore: RemindDays
  notes: string
}

export type DateFormField = 'title' | 'date' | 'kind' | 'remindDaysBefore' | 'notes'
export type DateFormIssue = 'required' | 'tooLong' | 'invalid'

export function defaultDateForm(spaceType?: string): DateFormState {
  return {
    title: '',
    date: '',
    kind: spaceType === 'Couple' ? 'Anniversary' : 'Custom',
    repeatsYearly: true,
    remindDaysBefore: 1,
    notes: '',
  }
}

export function dateToForm(item: ImportantDate): DateFormState {
  return {
    title: item.title,
    date: item.date,
    kind: item.kind,
    repeatsYearly: item.repeatsYearly,
    remindDaysBefore: item.remindDaysBefore,
    notes: item.notes ?? '',
  }
}

export function isRealDateKey(value: string): boolean {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false
  const ms = Date.parse(`${value}T00:00:00Z`)
  return !Number.isNaN(ms) && new Date(ms).toISOString().slice(0, 10) === value
}

export function validateDateForm(form: DateFormState): Partial<Record<DateFormField, DateFormIssue>> {
  const issues: Partial<Record<DateFormField, DateFormIssue>> = {}
  const title = form.title.trim()
  if (!title) issues.title = 'required'
  else if (Array.from(title).length > maxDateTitleLength) issues.title = 'tooLong'
  if (!form.date) issues.date = 'required'
  else if (!isRealDateKey(form.date)) issues.date = 'invalid'
  if (Array.from(form.notes.trim()).length > maxDateNotesLength) issues.notes = 'tooLong'
  return issues
}

export function buildDateBody(form: DateFormState): ImportantDateBody {
  const notes = form.notes.trim()
  return {
    title: form.title.trim(),
    date: form.date,
    kind: form.kind,
    repeatsYearly: form.repeatsYearly,
    remindDaysBefore: form.remindDaysBefore,
    notes: notes || null,
  }
}

export function mapDateServerFields(fields: Record<string, string>): Partial<Record<DateFormField, string>> {
  const mapped: Partial<Record<DateFormField, string>> = {}
  for (const [name, message] of Object.entries(fields)) {
    if ((['title', 'date', 'kind', 'remindDaysBefore', 'notes'] as const).includes(name as DateFormField)) {
      mapped[name as DateFormField] ??= message
    }
  }
  return mapped
}

export function dateErrorKey(status: number): 'forbidden' | 'notFound' | 'generic' {
  if (status === 403) return 'forbidden'
  if (status === 404) return 'notFound'
  return 'generic'
}

export function formatDateKey(key: string, locale: string, withYear = true): string {
  if (!isRealDateKey(key)) return key
  return new Intl.DateTimeFormat(locale, {
    timeZone: 'UTC',
    day: 'numeric',
    month: 'long',
    ...(withYear ? { year: 'numeric' } : {}),
  }).format(Date.parse(`${key}T00:00:00Z`))
}

/** Next calendar day on or after `today` that the (month, day) of `key` falls on; 29 Feb moves to 28 Feb in common years. */
export function nextOccurrence(key: string, today: string): string {
  const [, month, day] = key.split('-').map(Number) as [number, number, number]
  const todayYear = Number(today.slice(0, 4))
  for (let year = todayYear; year <= todayYear + 8; year++) {
    const leap = (year % 4 === 0 && year % 100 !== 0) || year % 400 === 0
    const useDay = month === 2 && day === 29 && !leap ? 28 : day
    const candidate = `${String(year).padStart(4, '0')}-${String(month).padStart(2, '0')}-${String(useDay).padStart(2, '0')}`
    if (compareKeys(candidate, today) >= 0) return candidate
  }
  return key
}

export function daysBetween(fromKey: string, toKey: string): number {
  return Math.round((Date.parse(`${toKey}T00:00:00Z`) - Date.parse(`${fromKey}T00:00:00Z`)) / 86_400_000)
}

/* ---------- ICS feed ---------- */

export function webcalUrl(url: string): string {
  return url.replace(/^https?:/i, 'webcal:')
}

export function absoluteFeedUrl(url: string, origin: string): string {
  if (/^https?:\/\//i.test(url)) return url
  return `${origin.replace(/\/$/, '')}${url.startsWith('/') ? '' : '/'}${url}`
}

export function googleSubscribeUrl(url: string): string {
  return `https://calendar.google.com/calendar/r?cid=${encodeURIComponent(webcalUrl(url))}`
}

export function outlookSubscribeUrl(url: string): string {
  return `https://outlook.live.com/calendar/0/addfromweb?url=${encodeURIComponent(url)}&name=Framily`
}
