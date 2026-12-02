import type { ExpenseAuthor } from './expenses'
import { addDays, compareKeys, dayKeyOf, localTimeZone, utcToZonedWall, zonedWallToUtc } from './events'
import { daysBetween } from './calendar'
import { isDateKey, safeHttpsUrl } from './lists'

export const maxFestivalName = 100
export const maxFestivalLocation = 100
export const maxFestivalNotes = 1000
export const maxFestivalDays = 14
export const maxFestivals = 20
export const maxActs = 400
export const maxActName = 100
export const maxActStage = 60
/** An act without an end time is treated as this long when looking for overlaps. */
export const defaultActMinutes = 60

export interface Festival {
  id: string
  spaceId: string
  tripId: string | null
  name: string
  location: string | null
  startDate: string
  endDate: string
  url: string | null
  notes: string | null
  createdBy: ExpenseAuthor
  createdAt: string
  acts: number
  myActs: number
}

export interface FestivalAct {
  id: string
  festivalId: string
  name: string
  stage: string | null
  startsAt: string
  endsAt: string | null
  notes: string | null
  wantCount: number
  wantedByMe: boolean
  clashes: string[]
}

export interface GroupRow {
  actId: string
  users: ExpenseAuthor[]
}

export type FestivalView = 'all' | 'mine' | 'group'

/* ---------- normalising loosely specified responses ---------- */

export function normalizeFestivals(raw: unknown): Festival[] {
  const source = Array.isArray(raw) ? raw : (raw as { items?: unknown } | null)?.items
  return Array.isArray(source) ? (source as Festival[]) : []
}

export function normalizeActs(raw: unknown): FestivalAct[] {
  const holder = raw as { items?: unknown, acts?: unknown } | null
  const source = Array.isArray(raw) ? raw : holder?.acts ?? holder?.items
  if (!Array.isArray(source)) return []
  return (source as FestivalAct[]).map((act) => ({ ...act, clashes: act.clashes ?? [], wantCount: act.wantCount ?? 0, wantedByMe: !!act.wantedByMe }))
}

export function normalizeGroup(raw: unknown): GroupRow[] {
  const holder = raw as { items?: unknown, acts?: unknown } | null
  const source = Array.isArray(raw) ? raw : holder?.acts ?? holder?.items
  if (!Array.isArray(source)) return []
  return source.flatMap((row: { actId?: string, id?: string, users?: ExpenseAuthor[], members?: ExpenseAuthor[], wantedBy?: ExpenseAuthor[] }) => {
    const actId = row.actId ?? row.id
    return actId ? [{ actId, users: row.users ?? row.members ?? row.wantedBy ?? [] }] : []
  })
}

/* ---------- time and days ---------- */

export function actRange(act: Pick<FestivalAct, 'startsAt' | 'endsAt'>): { start: number, end: number } {
  const start = Date.parse(act.startsAt)
  const end = act.endsAt ? Date.parse(act.endsAt) : Number.NaN
  return { start, end: Number.isNaN(end) || end <= start ? start + defaultActMinutes * 60_000 : end }
}

export function actsOverlap(a: Pick<FestivalAct, 'startsAt' | 'endsAt'>, b: Pick<FestivalAct, 'startsAt' | 'endsAt'>): boolean {
  const left = actRange(a)
  const right = actRange(b)
  return left.start < right.end && right.start < left.end
}

export function sortActs<T extends Pick<FestivalAct, 'startsAt' | 'name' | 'id'>>(acts: readonly T[]): T[] {
  return [...acts].sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt) || a.name.localeCompare(b.name) || a.id.localeCompare(b.id))
}

/** For every act the person wants, the other acts they want that overlap it in time. */
export function computeClashes(acts: readonly FestivalAct[]): Map<string, string[]> {
  const wanted = acts.filter((act) => act.wantedByMe)
  const result = new Map<string, string[]>()
  for (const act of wanted) {
    result.set(act.id, wanted.filter((other) => other.id !== act.id && actsOverlap(act, other)).map((other) => other.id))
  }
  return result
}

/** Applies locally computed clashes so the warning shows right away, before the server's answer arrives. */
export function withLocalClashes(acts: readonly FestivalAct[]): FestivalAct[] {
  const clashes = computeClashes(acts)
  return acts.map((act) => ({ ...act, clashes: clashes.get(act.id) ?? [] }))
}

/** Names of the acts an act overlaps with, in time order, ready to show as "Overlaps with X". */
export function clashNames(act: Pick<FestivalAct, 'clashes'>, acts: readonly FestivalAct[]): string[] {
  const byId = new Map(acts.map((entry) => [entry.id, entry]))
  return sortActs(act.clashes.flatMap((id) => (byId.has(id) ? [byId.get(id)!] : []))).map((entry) => entry.name)
}

export function joinNames(names: readonly string[]): string {
  return names.join(', ')
}

export function applyWant(acts: readonly FestivalAct[], actId: string, want: boolean): FestivalAct[] {
  return withLocalClashes(acts.map((act) => {
    if (act.id !== actId || act.wantedByMe === want) return act
    return { ...act, wantedByMe: want, wantCount: Math.max(0, act.wantCount + (want ? 1 : -1)) }
  }))
}

export function actDayKey(act: Pick<FestivalAct, 'startsAt'>, zone = localTimeZone()): string {
  return dayKeyOf(Date.parse(act.startsAt), zone)
}

export function festivalDayKeys(startDate: string, endDate: string): string[] {
  if (!isDateKey(startDate) || !isDateKey(endDate)) return []
  const length = daysBetween(startDate, endDate) + 1
  if (length < 1 || length > maxFestivalDays) return []
  return Array.from({ length }, (_, index) => addDays(startDate, index))
}

/** The festival days plus any day an act falls on outside them, in order. */
export function scheduleDays(festival: Pick<Festival, 'startDate' | 'endDate'>, acts: readonly FestivalAct[], zone = localTimeZone()): string[] {
  const days = new Set(festivalDayKeys(festival.startDate, festival.endDate))
  for (const act of acts) days.add(actDayKey(act, zone))
  return [...days].sort(compareKeys)
}

export function stagesOf(acts: readonly FestivalAct[]): string[] {
  return [...new Set(acts.flatMap((act) => (act.stage ? [act.stage] : [])))].sort((a, b) => a.localeCompare(b))
}

export interface ActFilter {
  day: string | null
  stage: string | null
  view: FestivalView
}

export function filterActs(acts: readonly FestivalAct[], filter: ActFilter, zone = localTimeZone()): FestivalAct[] {
  return sortActs(acts.filter((act) => {
    if (filter.view === 'mine' && !act.wantedByMe) return false
    if (filter.stage && act.stage !== filter.stage) return false
    if (filter.view !== 'mine' && filter.day && actDayKey(act, zone) !== filter.day) return false
    return true
  }))
}

export function groupByDay(acts: readonly FestivalAct[], zone = localTimeZone()): { day: string, acts: FestivalAct[] }[] {
  const groups = new Map<string, FestivalAct[]>()
  for (const act of sortActs(acts)) {
    const key = actDayKey(act, zone)
    groups.set(key, [...(groups.get(key) ?? []), act])
  }
  return [...groups.entries()].sort(([a], [b]) => compareKeys(a, b)).map(([day, list]) => ({ day, acts: list }))
}

export function formatActTime(act: Pick<FestivalAct, 'startsAt' | 'endsAt'>, locale: string, zone = localTimeZone()): string {
  const format = new Intl.DateTimeFormat(locale, { timeZone: zone, hour: '2-digit', minute: '2-digit' })
  const start = Date.parse(act.startsAt)
  if (Number.isNaN(start)) return ''
  if (!act.endsAt) return format.format(start)
  return `${format.format(start)} - ${format.format(Date.parse(act.endsAt))}`
}

export function formatDayTab(key: string, locale: string): { weekday: string, date: string } {
  const ms = Date.parse(`${key}T00:00:00Z`)
  return {
    weekday: new Intl.DateTimeFormat(locale, { timeZone: 'UTC', weekday: 'short' }).format(ms),
    date: new Intl.DateTimeFormat(locale, { timeZone: 'UTC', day: 'numeric', month: 'short' }).format(ms),
  }
}

/** The day to open first: today when it is a festival day, otherwise the first day with acts. */
export function defaultDay(days: readonly string[], today: string): string | null {
  if (!days.length) return null
  return days.includes(today) ? today : days[0]!
}

/* ---------- forms ---------- */

export interface FestivalFormState {
  name: string
  location: string
  startDate: string
  endDate: string
  url: string
  notes: string
}

export type FestivalFormField = 'name' | 'location' | 'startDate' | 'endDate' | 'url' | 'notes'
export type FestivalFormErrors = Partial<Record<FestivalFormField, string>>

const chars = (value: string) => Array.from(value).length

export function emptyFestivalForm(): FestivalFormState {
  return { name: '', location: '', startDate: '', endDate: '', url: '', notes: '' }
}

export function festivalToForm(festival: Festival): FestivalFormState {
  return {
    name: festival.name,
    location: festival.location ?? '',
    startDate: festival.startDate,
    endDate: festival.endDate,
    url: festival.url ?? '',
    notes: festival.notes ?? '',
  }
}

export function validateFestivalForm(form: FestivalFormState): FestivalFormErrors {
  const errors: FestivalFormErrors = {}
  const name = form.name.trim()
  if (!name) errors.name = 'festivals.form.validation.nameRequired'
  else if (chars(name) > maxFestivalName) errors.name = 'festivals.form.validation.nameTooLong'
  if (chars(form.location.trim()) > maxFestivalLocation) errors.location = 'festivals.form.validation.locationTooLong'
  if (chars(form.notes.trim()) > maxFestivalNotes) errors.notes = 'festivals.form.validation.notesTooLong'
  if (!form.startDate) errors.startDate = 'festivals.form.validation.startRequired'
  else if (!isDateKey(form.startDate)) errors.startDate = 'festivals.form.validation.dateInvalid'
  if (!form.endDate) errors.endDate = 'festivals.form.validation.endRequired'
  else if (!isDateKey(form.endDate)) errors.endDate = 'festivals.form.validation.dateInvalid'
  if (!errors.startDate && !errors.endDate) {
    const length = daysBetween(form.startDate, form.endDate) + 1
    if (length < 1) errors.endDate = 'festivals.form.validation.endBeforeStart'
    else if (length > maxFestivalDays) errors.endDate = 'festivals.form.validation.tooLong'
  }
  const url = form.url.trim()
  if (url && !safeHttpsUrl(url)) errors.url = 'festivals.form.validation.urlInvalid'
  return errors
}

export function buildFestivalBody(form: FestivalFormState) {
  return {
    name: form.name.trim(),
    location: form.location.trim() || null,
    startDate: form.startDate,
    endDate: form.endDate,
    url: form.url.trim() || null,
    notes: form.notes.trim() || null,
  }
}

export function mapFestivalServerFields(fields: Record<string, string>): FestivalFormErrors {
  const mapped: FestivalFormErrors = {}
  for (const name of ['name', 'location', 'startDate', 'endDate', 'url', 'notes'] as const) {
    if (fields[name]) mapped[name] = fields[name]
  }
  return mapped
}

export interface ActFormState {
  name: string
  stage: string
  startsAt: string
  endsAt: string
  notes: string
}

export type ActFormField = 'name' | 'stage' | 'startsAt' | 'endsAt' | 'notes'
export type ActFormErrors = Partial<Record<ActFormField, string>>

export function emptyActForm(day = '', stage = ''): ActFormState {
  return { name: '', stage, startsAt: day ? `${day}T18:00` : '', endsAt: '', notes: '' }
}

export function actToForm(act: FestivalAct, zone = localTimeZone()): ActFormState {
  return {
    name: act.name,
    stage: act.stage ?? '',
    startsAt: utcToZonedWall(act.startsAt, zone),
    endsAt: act.endsAt ? utcToZonedWall(act.endsAt, zone) : '',
    notes: act.notes ?? '',
  }
}

export function validateActForm(form: ActFormState, zone = localTimeZone()): ActFormErrors {
  const errors: ActFormErrors = {}
  const name = form.name.trim()
  if (!name) errors.name = 'festivals.acts.validation.nameRequired'
  else if (chars(name) > maxActName) errors.name = 'festivals.acts.validation.nameTooLong'
  if (chars(form.stage.trim()) > maxActStage) errors.stage = 'festivals.acts.validation.stageTooLong'
  if (chars(form.notes.trim()) > maxFestivalNotes) errors.notes = 'festivals.acts.validation.notesTooLong'
  const start = form.startsAt ? zonedWallToUtc(form.startsAt, zone) : null
  const end = form.endsAt ? zonedWallToUtc(form.endsAt, zone) : null
  if (!form.startsAt) errors.startsAt = 'festivals.acts.validation.startRequired'
  else if (!start) errors.startsAt = 'festivals.acts.validation.dateInvalid'
  if (form.endsAt && !end) errors.endsAt = 'festivals.acts.validation.dateInvalid'
  else if (start && end && end <= start) errors.endsAt = 'festivals.acts.validation.endBeforeStart'
  return errors
}

export function buildActBody(form: ActFormState, zone = localTimeZone()) {
  return {
    name: form.name.trim(),
    stage: form.stage.trim() || null,
    startsAt: zonedWallToUtc(form.startsAt, zone),
    endsAt: form.endsAt ? zonedWallToUtc(form.endsAt, zone) : null,
    notes: form.notes.trim() || null,
  }
}

export function mapActServerFields(fields: Record<string, string>): ActFormErrors {
  const mapped: ActFormErrors = {}
  for (const name of ['name', 'stage', 'startsAt', 'endsAt', 'notes'] as const) {
    if (fields[name]) mapped[name] = fields[name]
  }
  return mapped
}

/* ---------- errors ---------- */

const errorKeys: Record<string, string> = {
  limit_reached: 'festivals.errors.limitReached',
  space_archived: 'trips.errors.spaceArchived',
  module_disabled: 'trips.errors.moduleDisabled',
}

export function festivalErrorKey(error: { status: number, code?: string }, fallback = 'festivals.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'trips.errors.forbidden'
  if (error.status === 404) return 'trips.errors.notFound'
  return fallback
}
