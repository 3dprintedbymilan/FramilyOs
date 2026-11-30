import type { FeedAuthor } from './feed'
import type { SpaceMember } from './spaces'

export const rsvpStatuses = ['Going', 'Maybe', 'Declined'] as const
export type RsvpStatus = (typeof rsvpStatuses)[number]

export const maxTitleLength = 120
export const maxDescriptionLength = 2000
export const maxLocationLength = 200
export const minCapacity = 1
export const maxCapacity = 1000
export const maxRangeDays = 62

export interface EventItem {
  id: string
  spaceId: string
  title: string
  description: string | null
  startsAt: string
  endsAt: string | null
  timeZone: string
  allDay: boolean
  location: string | null
  coverImageUrl: string | null
  coverImageKey: string | null
  capacity: number | null
  rsvpClosed: boolean
  createdBy: FeedAuthor
  createdAt: string
  updatedAt: string | null
  goingCount: number
  maybeCount: number
  declinedCount: number
  myRsvp: RsvpStatus | null
  canManage: boolean
}

export interface Attendee {
  user: FeedAuthor
  status: RsvpStatus
  respondedAt: string
}

export interface UpcomingItem {
  event: EventItem
  spaceName: string
}

export interface EventBody {
  title: string
  description: string | null
  startsAt: string
  endsAt: string | null
  timeZone: string
  allDay: boolean
  location: string | null
  capacity: number | null
  coverImageKey: string | null
  rsvpClosed?: boolean
}

const DAY = 86_400_000
const MINUTE = 60_000

/* ---------- time zones ---------- */

const formatters = new Map<string, Intl.DateTimeFormat>()

function partsFormatter(timeZone: string): Intl.DateTimeFormat {
  let formatter = formatters.get(timeZone)
  if (!formatter) {
    formatter = new Intl.DateTimeFormat('en-US', {
      timeZone,
      hourCycle: 'h23',
      year: 'numeric',
      month: 'numeric',
      day: 'numeric',
      hour: 'numeric',
      minute: 'numeric',
      second: 'numeric',
    })
    formatters.set(timeZone, formatter)
  }
  return formatter
}

export interface WallParts {
  year: number
  month: number
  day: number
  hour: number
  minute: number
  second: number
}

export function zonedParts(ms: number, timeZone: string): WallParts {
  const result: Record<string, number> = {}
  for (const part of partsFormatter(timeZone).formatToParts(new Date(ms))) {
    if (part.type !== 'literal') result[part.type] = Number(part.value)
  }
  return {
    year: result.year!,
    month: result.month!,
    day: result.day!,
    hour: result.hour! === 24 ? 0 : result.hour!,
    minute: result.minute!,
    second: result.second!,
  }
}

export function offsetMs(ms: number, timeZone: string): number {
  const p = zonedParts(ms, timeZone)
  return Date.UTC(p.year, p.month - 1, p.day, p.hour, p.minute, p.second) - Math.floor(ms / 1000) * 1000
}

export function isValidTimeZone(timeZone: string): boolean {
  try {
    new Intl.DateTimeFormat('en-US', { timeZone })
    return true
  }
  catch {
    return false
  }
}

export function localTimeZone(): string {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'
  }
  catch {
    return 'UTC'
  }
}

const fallbackZones = [
  'UTC', 'Europe/Brussels', 'Europe/Amsterdam', 'Europe/London', 'Europe/Paris', 'Europe/Berlin', 'Europe/Madrid',
  'Europe/Rome', 'Europe/Lisbon', 'Europe/Athens', 'America/New_York', 'America/Chicago', 'America/Denver',
  'America/Los_Angeles', 'America/Sao_Paulo', 'Asia/Dubai', 'Asia/Kolkata', 'Asia/Singapore', 'Asia/Tokyo',
  'Australia/Sydney', 'Pacific/Auckland',
]

export function timeZoneOptions(extra: readonly string[] = []): string[] {
  let zones: string[] = []
  try {
    const supported = (Intl as unknown as { supportedValuesOf?: (key: string) => string[] }).supportedValuesOf
    zones = supported ? supported('timeZone') : []
  }
  catch {
    zones = []
  }
  if (!zones.length) zones = [...fallbackZones]
  const all = new Set<string>(['UTC', ...zones])
  for (const zone of extra) if (zone && isValidTimeZone(zone)) all.add(zone)
  return [...all].sort((a, b) => a.localeCompare(b))
}

/* ---------- wall clock <-> instant ---------- */

const wallPattern = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2}))?$/

function pad(value: number, length = 2): string {
  return String(value).padStart(length, '0')
}

export function parseWall(wall: string): number | null {
  const match = wallPattern.exec(wall)
  if (!match) return null
  const [, y, mo, d, h, mi, s] = match
  const ms = Date.UTC(Number(y), Number(mo) - 1, Number(d), Number(h), Number(mi), Number(s ?? 0))
  const check = new Date(ms)
  if (check.getUTCFullYear() !== Number(y) || check.getUTCMonth() !== Number(mo) - 1 || check.getUTCDate() !== Number(d)
    || check.getUTCHours() !== Number(h) || check.getUTCMinutes() !== Number(mi)) return null
  return ms
}

export function formatWall(parts: Pick<WallParts, 'year' | 'month' | 'day' | 'hour' | 'minute'>): string {
  return `${pad(parts.year, 4)}-${pad(parts.month)}-${pad(parts.day)}T${pad(parts.hour)}:${pad(parts.minute)}`
}

/**
 * Converts a wall-clock time typed in a given IANA zone to the UTC instant (ms).
 * Ambiguous times (clocks going back) resolve to the first occurrence; times that do not
 * exist (clocks going forward) are shifted forward by the length of the gap.
 */
export function zonedWallToUtcMs(wall: string, timeZone: string): number | null {
  const w = parseWall(wall)
  if (w === null) return null
  const before = offsetMs(w - DAY, timeZone)
  const after = offsetMs(w + DAY, timeZone)
  const valid = [...new Set([before, after])]
    .map((offset) => w - offset)
    .filter((candidate) => offsetMs(candidate, timeZone) === w - candidate)
  if (valid.length) return Math.min(...valid)
  return w - before
}

export function zonedWallToUtc(wall: string, timeZone: string): string | null {
  const ms = zonedWallToUtcMs(wall, timeZone)
  return ms === null ? null : new Date(ms).toISOString()
}

export function utcToZonedWall(instant: string | number, timeZone: string): string {
  const ms = typeof instant === 'number' ? instant : Date.parse(instant)
  return formatWall(zonedParts(ms, timeZone))
}

/* ---------- day keys ---------- */

export function dayKeyOf(ms: number, timeZone: string): string {
  const p = zonedParts(ms, timeZone)
  return `${pad(p.year, 4)}-${pad(p.month)}-${pad(p.day)}`
}

export function addDays(key: string, days: number): string {
  const [y, m, d] = key.split('-').map(Number) as [number, number, number]
  const date = new Date(Date.UTC(y, m - 1, d + days))
  return `${pad(date.getUTCFullYear(), 4)}-${pad(date.getUTCMonth() + 1)}-${pad(date.getUTCDate())}`
}

export function compareKeys(a: string, b: string): number {
  return a < b ? -1 : a > b ? 1 : 0
}

export function startOfDayMs(key: string, timeZone: string): number {
  return zonedWallToUtcMs(`${key}T00:00`, timeZone)!
}

/* ---------- form <-> API ---------- */

export interface EventFormState {
  title: string
  description: string
  allDay: boolean
  start: string
  end: string
  timeZone: string
  location: string
  capacity: string
}

export type EventFormField = 'title' | 'description' | 'start' | 'end' | 'timeZone' | 'location' | 'capacity'
export type EventFormIssue = 'required' | 'tooLong' | 'invalid' | 'endBeforeStart' | 'capacityRange'

export function defaultEventForm(now: Date, timeZone: string): EventFormState {
  const nextHour = Math.ceil((now.getTime() + MINUTE) / (60 * MINUTE)) * 60 * MINUTE
  const start = utcToZonedWall(nextHour, timeZone)
  return {
    title: '',
    description: '',
    allDay: false,
    start,
    end: utcToZonedWall(nextHour + 60 * MINUTE, timeZone),
    timeZone,
    location: '',
    capacity: '',
  }
}

export function eventToForm(event: EventItem): EventFormState {
  const tz = event.timeZone
  const startMs = Date.parse(event.startsAt)
  const endMs = event.endsAt ? Date.parse(event.endsAt) : null
  return {
    title: event.title,
    description: event.description ?? '',
    allDay: event.allDay,
    start: event.allDay ? `${dayKeyOf(startMs, tz)}T00:00` : utcToZonedWall(startMs, tz),
    end: endMs === null ? '' : event.allDay ? `${dayKeyOf(Math.max(startMs, endMs - 1), tz)}T00:00` : utcToZonedWall(endMs, tz),
    timeZone: tz,
    location: event.location ?? '',
    capacity: event.capacity === null ? '' : String(event.capacity),
  }
}

function capacityValue(raw: string): number | null | 'invalid' {
  const text = String(raw ?? '').trim()
  if (!text) return null
  if (!/^\d+$/.test(text)) return 'invalid'
  const value = Number(text)
  return value >= minCapacity && value <= maxCapacity ? value : 'invalid'
}

export function validateEventForm(form: EventFormState): Partial<Record<EventFormField, EventFormIssue>> {
  const issues: Partial<Record<EventFormField, EventFormIssue>> = {}
  const title = form.title.trim()
  if (!title) issues.title = 'required'
  else if (Array.from(title).length > maxTitleLength) issues.title = 'tooLong'
  if (form.description.trim().length > maxDescriptionLength) issues.description = 'tooLong'
  if (form.location.trim().length > maxLocationLength) issues.location = 'tooLong'
  if (!isValidTimeZone(form.timeZone)) issues.timeZone = 'invalid'
  if (capacityValue(form.capacity) === 'invalid') issues.capacity = 'capacityRange'

  const startDate = form.start.slice(0, 10)
  const endDate = form.end.slice(0, 10)
  if (form.allDay) {
    if (!/^\d{4}-\d{2}-\d{2}$/.test(startDate) || parseWall(`${startDate}T00:00`) === null) issues.start = 'required'
    else if (endDate && endDate < startDate) issues.end = 'endBeforeStart'
  }
  else {
    const start = parseWall(form.start)
    if (start === null) issues.start = 'required'
    else if (form.end) {
      const end = parseWall(form.end)
      if (end === null) issues.end = 'invalid'
      else if (end <= start) issues.end = 'endBeforeStart'
    }
  }
  return issues
}

/**
 * Builds the API body. All-day events run from the start of the first day to the start of
 * the day after the last day (exclusive end), both in the event's time zone.
 * Assumes validateEventForm returned no issues.
 */
export function buildEventBody(form: EventFormState, coverImageKey: string | null, extra: { rsvpClosed?: boolean } = {}): EventBody {
  const tz = form.timeZone
  let startsAt: string
  let endsAt: string | null
  if (form.allDay) {
    const startDate = form.start.slice(0, 10)
    const endDate = form.end.slice(0, 10)
    startsAt = zonedWallToUtc(`${startDate}T00:00`, tz)!
    endsAt = endDate ? zonedWallToUtc(`${addDays(endDate, 1)}T00:00`, tz)! : null
  }
  else {
    startsAt = zonedWallToUtc(form.start, tz)!
    endsAt = form.end ? zonedWallToUtc(form.end, tz) : null
  }
  const capacity = capacityValue(form.capacity)
  return {
    title: form.title.trim(),
    description: form.description.trim() || null,
    startsAt,
    endsAt,
    timeZone: tz,
    allDay: form.allDay,
    location: form.location.trim() || null,
    capacity: capacity === 'invalid' ? null : capacity,
    coverImageKey,
    ...(extra.rsvpClosed === undefined ? {} : { rsvpClosed: extra.rsvpClosed }),
  }
}

export function eventToBody(event: EventItem, overrides: Partial<EventBody> = {}): EventBody {
  return {
    title: event.title,
    description: event.description,
    startsAt: event.startsAt,
    endsAt: event.endsAt,
    timeZone: event.timeZone,
    allDay: event.allDay,
    location: event.location,
    capacity: event.capacity,
    coverImageKey: event.coverImageKey,
    rsvpClosed: event.rsvpClosed,
    ...overrides,
  }
}

const serverFieldMap: Record<string, EventFormField | 'coverImageKey'> = {
  title: 'title',
  description: 'description',
  startsAt: 'start',
  endsAt: 'end',
  timeZone: 'timeZone',
  location: 'location',
  capacity: 'capacity',
  coverImageKey: 'coverImageKey',
}

export function mapServerFields(fields: Record<string, string>): Partial<Record<EventFormField | 'coverImageKey', string>> {
  const mapped: Partial<Record<EventFormField | 'coverImageKey', string>> = {}
  for (const [name, message] of Object.entries(fields)) {
    const target = serverFieldMap[name]
    if (target && message) mapped[target] = message
  }
  return mapped
}

/* ---------- formatting ---------- */

export interface EventWhen {
  text: string
  /** Short zone name, only when the event zone differs from the viewer zone. */
  zoneLabel: string | null
}

function zoneName(ms: number, timeZone: string, locale: string): string {
  const part = new Intl.DateTimeFormat(locale, { timeZone, timeZoneName: 'short' })
    .formatToParts(new Date(ms))
    .find((item) => item.type === 'timeZoneName')
  return part?.value ?? timeZone
}

export function formatEventWhen(event: Pick<EventItem, 'startsAt' | 'endsAt' | 'timeZone' | 'allDay'>, locale: string, viewerZone: string = localTimeZone()): EventWhen {
  const tz = event.timeZone
  const startMs = Date.parse(event.startsAt)
  const endMs = event.endsAt ? Date.parse(event.endsAt) : null
  const dateFormat = new Intl.DateTimeFormat(locale, { timeZone: tz, weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' })
  const timeFormat = new Intl.DateTimeFormat(locale, { timeZone: tz, hour: '2-digit', minute: '2-digit' })
  const startKey = dayKeyOf(startMs, tz)
  let text: string
  if (event.allDay) {
    const lastKey = endMs === null ? startKey : dayKeyOf(Math.max(startMs, endMs - 1), tz)
    text = lastKey === startKey ? dateFormat.format(startMs) : `${dateFormat.format(startMs)} – ${dateFormat.format(Math.max(startMs, endMs! - 1))}`
    return { text, zoneLabel: null }
  }
  const startText = `${dateFormat.format(startMs)}, ${timeFormat.format(startMs)}`
  if (endMs === null) {
    text = startText
  }
  else if (dayKeyOf(endMs, tz) === startKey) {
    text = `${startText} – ${timeFormat.format(endMs)}`
  }
  else {
    text = `${startText} – ${dateFormat.format(endMs)}, ${timeFormat.format(endMs)}`
  }
  return { text, zoneLabel: tz === viewerZone ? null : zoneName(startMs, tz, locale) }
}

export function formatDayHeading(key: string, locale: string): string {
  return new Intl.DateTimeFormat(locale, { timeZone: 'UTC', weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })
    .format(Date.parse(`${key}T00:00:00Z`))
}

export function formatMonthLabel(year: number, month: number, locale: string): string {
  return new Intl.DateTimeFormat(locale, { timeZone: 'UTC', month: 'long', year: 'numeric' }).format(Date.UTC(year, month, 1))
}

export function weekdayLabels(locale: string): { short: string, long: string }[] {
  const short = new Intl.DateTimeFormat(locale, { timeZone: 'UTC', weekday: 'short' })
  const long = new Intl.DateTimeFormat(locale, { timeZone: 'UTC', weekday: 'long' })
  // 2024-01-01 is a Monday.
  return Array.from({ length: 7 }, (_, index) => {
    const ms = Date.UTC(2024, 0, 1 + index)
    return { short: short.format(ms), long: long.format(ms) }
  })
}

/* ---------- month grid ---------- */

export interface GridDay {
  key: string
  day: number
  inMonth: boolean
  isToday: boolean
}

export function todayKey(now: Date = new Date(), timeZone: string = localTimeZone()): string {
  return dayKeyOf(now.getTime(), timeZone)
}

/** Weeks start on Monday. `month` is zero-based. */
export function buildMonthGrid(year: number, month: number, today: string): GridDay[][] {
  const first = Date.UTC(year, month, 1)
  const offset = (new Date(first).getUTCDay() + 6) % 7
  const daysInMonth = new Date(Date.UTC(year, month + 1, 0)).getUTCDate()
  const weekCount = Math.ceil((offset + daysInMonth) / 7)
  const firstKey = `${pad(year, 4)}-${pad(month + 1)}-01`
  const weeks: GridDay[][] = []
  for (let w = 0; w < weekCount; w++) {
    const week: GridDay[] = []
    for (let d = 0; d < 7; d++) {
      const key = addDays(firstKey, w * 7 + d - offset)
      const [y, m, day] = key.split('-').map(Number) as [number, number, number]
      week.push({ key, day, inMonth: y === year && m - 1 === month, isToday: key === today })
    }
    weeks.push(week)
  }
  return weeks
}

export function monthOfKey(key: string): { year: number, month: number } {
  const [y, m] = key.split('-').map(Number) as [number, number]
  return { year: y, month: m - 1 }
}

export function shiftMonth(year: number, month: number, delta: number): { year: number, month: number } {
  const date = new Date(Date.UTC(year, month + delta, 1))
  return { year: date.getUTCFullYear(), month: date.getUTCMonth() }
}

/** ISO range for a month grid, padded by a day each side to cover events in other zones. */
export function gridRange(weeks: GridDay[][], timeZone: string = localTimeZone()): { from: string, to: string } {
  const first = weeks[0]![0]!.key
  const last = weeks[weeks.length - 1]![6]!.key
  return {
    from: new Date(startOfDayMs(addDays(first, -1), timeZone)).toISOString(),
    to: new Date(startOfDayMs(addDays(last, 2), timeZone)).toISOString(),
  }
}

export function eventDayKeys(event: Pick<EventItem, 'startsAt' | 'endsAt' | 'timeZone' | 'allDay'>): string[] {
  const tz = event.timeZone
  const startMs = Date.parse(event.startsAt)
  const startKey = dayKeyOf(startMs, tz)
  const endMs = event.endsAt ? Date.parse(event.endsAt) : null
  const lastKey = endMs === null ? startKey : dayKeyOf(Math.max(startMs, endMs - 1), tz)
  const keys = [startKey]
  let current = startKey
  while (compareKeys(current, lastKey) < 0 && keys.length < maxRangeDays) {
    current = addDays(current, 1)
    keys.push(current)
  }
  return keys
}

export function groupEventsByDay<T extends Pick<EventItem, 'startsAt' | 'endsAt' | 'timeZone' | 'allDay'>>(events: readonly T[]): Map<string, T[]> {
  const grouped = new Map<string, T[]>()
  for (const event of events) {
    for (const key of eventDayKeys(event)) {
      const list = grouped.get(key) ?? []
      list.push(event)
      grouped.set(key, list)
    }
  }
  for (const list of grouped.values()) list.sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))
  return grouped
}

export type DayMove = 'left' | 'right' | 'up' | 'down' | 'home' | 'end' | 'pageUp' | 'pageDown'

export function moveDay(key: string, move: DayMove): string {
  switch (move) {
    case 'left': return addDays(key, -1)
    case 'right': return addDays(key, 1)
    case 'up': return addDays(key, -7)
    case 'down': return addDays(key, 7)
    case 'home': return addDays(key, -(((new Date(`${key}T00:00:00Z`).getUTCDay()) + 6) % 7))
    case 'end': return addDays(key, 6 - (((new Date(`${key}T00:00:00Z`).getUTCDay()) + 6) % 7))
    case 'pageUp':
    case 'pageDown': {
      const { year, month } = monthOfKey(key)
      const day = Number(key.slice(8, 10))
      const target = shiftMonth(year, month, move === 'pageUp' ? -1 : 1)
      const lastDay = new Date(Date.UTC(target.year, target.month + 1, 0)).getUTCDate()
      return `${pad(target.year, 4)}-${pad(target.month + 1)}-${pad(Math.min(day, lastDay))}`
    }
  }
}

/* ---------- attendees ---------- */

export interface AttendeeGroups {
  Going: Attendee[]
  Maybe: Attendee[]
  Declined: Attendee[]
  pending: Pick<SpaceMember, 'userId' | 'displayName' | 'hasAvatar'>[]
}

export function groupAttendees(
  attendees: readonly Attendee[],
  members: readonly Pick<SpaceMember, 'userId' | 'displayName' | 'hasAvatar'>[],
  excludedIds: readonly string[] = [],
): AttendeeGroups {
  const groups: AttendeeGroups = { Going: [], Maybe: [], Declined: [], pending: [] }
  const responded = new Set<string>()
  for (const attendee of attendees) {
    groups[attendee.status].push(attendee)
    responded.add(attendee.user.userId)
  }
  const excluded = new Set(excludedIds)
  groups.pending = members.filter((member) => !responded.has(member.userId) && !excluded.has(member.userId))
  return groups
}

export function isFull(event: Pick<EventItem, 'capacity' | 'goingCount'>): boolean {
  return event.capacity !== null && event.goingCount >= event.capacity
}

export function isPast(event: Pick<EventItem, 'startsAt' | 'endsAt'>, now: Date = new Date()): boolean {
  const end = event.endsAt ? Date.parse(event.endsAt) : Date.parse(event.startsAt)
  return end < now.getTime()
}

export function rsvpTone(status: RsvpStatus): 'success' | 'warning' | 'neutral' {
  return status === 'Going' ? 'success' : status === 'Maybe' ? 'warning' : 'neutral'
}
