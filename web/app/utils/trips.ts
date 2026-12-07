import { daysBetween } from './calendar'
import type { ExpenseAuthor } from './expenses'
import { addDays, compareKeys, localTimeZone, utcToZonedWall, zonedWallToUtc } from './events'
import { isDateKey, safeHttpsUrl } from './lists'
import { currencyCodes, formatAmountInput, formatMoney, isSupportedCurrency, parseAmount } from './money'

export type TripAuthor = ExpenseAuthor

export const tripStatuses = ['Planning', 'Booked', 'Ongoing', 'Done', 'Cancelled'] as const
export type TripStatus = (typeof tripStatuses)[number]
export const manualTripStatuses = ['Planning', 'Booked'] as const

export const itineraryKinds = ['Activity', 'Transport', 'Stay', 'Food', 'Other'] as const
export type ItineraryKind = (typeof itineraryKinds)[number]

export const bookingKinds = ['Flight', 'Train', 'Hotel', 'Car', 'Activity', 'Other'] as const
export type BookingKind = (typeof bookingKinds)[number]
export const bookingStatuses = ['Idea', 'Booked', 'Cancelled'] as const
export type BookingStatus = (typeof bookingStatuses)[number]

export const packingTemplates = ['beach', 'city', 'camping', 'winter', 'festival'] as const
export type PackingTemplate = (typeof packingTemplates)[number]

export const maxTripName = 80
export const maxTripDestination = 100
export const maxTripDescription = 1000
export const maxTripDays = 60
export const maxItineraryTitle = 100
export const maxItineraryLocation = 150
export const maxItineraryNotes = 1000
export const maxItineraryItems = 300
export const maxBookingTitle = 100
export const maxBookingCode = 40
export const maxBookingNotes = 1000
export const maxTripsPerSpace = 100

export interface TripCounts {
  itineraryItems: number
  bookings: number
  packingItems: number
  packedItems: number
}

export interface Trip {
  id: string
  spaceId: string
  name: string
  destination: string | null
  startDate: string | null
  endDate: string | null
  description: string | null
  coverMediaItemId: string | null
  status: TripStatus
  budgetCents: number | null
  currency: string
  participants: TripAuthor[]
  createdBy: TripAuthor
  createdAt: string
  updatedAt: string
  canManage: boolean
  counts: TripCounts
  spentCents: number
}

export interface ItineraryItem {
  id: string
  tripId: string
  day: string
  startTime: string | null
  endTime: string | null
  title: string
  location: string | null
  notes: string | null
  url: string | null
  kind: ItineraryKind
  position: number
  createdBy: TripAuthor
  createdAt: string
}

export interface ItineraryDay {
  day: string
  items: ItineraryItem[]
}

export interface Booking {
  id: string
  tripId: string
  kind: BookingKind
  title: string
  provider: string | null
  confirmationCode: string | null
  startsAt: string | null
  endsAt: string | null
  location: string | null
  url: string | null
  costCents: number | null
  currency: string
  paidBy: TripAuthor | null
  sharedExpenseId: string | null
  notes: string | null
  status: BookingStatus
  createdBy: TripAuthor
  createdAt: string
}

export interface BudgetSummary {
  budgetCents: number | null
  spentCents: number
  byKind: { kind: BookingKind, cents: number }[]
  byPerson: { user: TripAuthor, paidCents: number }[]
  remainingCents: number | null
}

export interface TripBody {
  name: string
  destination: string | null
  startDate: string | null
  endDate: string | null
  description: string | null
  budgetCents: number | null
  currency: string
  status?: TripStatus
}

/* ---------- dates ---------- */

/** Every day of the range, inclusive. Empty when the range is incomplete, reversed or longer than the 60 day limit. */
export function tripDayKeys(startDate: string | null, endDate: string | null): string[] {
  if (!startDate || !endDate || !isDateKey(startDate) || !isDateKey(endDate)) return []
  const length = daysBetween(startDate, endDate) + 1
  if (length < 1 || length > maxTripDays) return []
  return Array.from({ length }, (_, index) => addDays(startDate, index))
}

export function tripLength(trip: Pick<Trip, 'startDate' | 'endDate'>): number {
  return trip.startDate && trip.endDate ? Math.max(0, daysBetween(trip.startDate, trip.endDate) + 1) : 0
}

export function formatDateRange(startDate: string | null, endDate: string | null, locale: string): string {
  if (!startDate) return ''
  const format = new Intl.DateTimeFormat(locale, { timeZone: 'UTC', day: 'numeric', month: 'short', year: 'numeric' })
  const start = Date.parse(`${startDate}T00:00:00Z`)
  if (!endDate || endDate === startDate) return format.format(start)
  return format.formatRange(start, Date.parse(`${endDate}T00:00:00Z`))
}

export type TripCountdown =
  | { kind: 'none' }
  | { kind: 'until', days: number }
  | { kind: 'today' }
  | { kind: 'ongoing', day: number, total: number }
  | { kind: 'ended', days: number }

export function tripCountdown(trip: Pick<Trip, 'startDate' | 'endDate' | 'status'>, today: string): TripCountdown {
  if (!trip.startDate) return { kind: 'none' }
  const end = trip.endDate ?? trip.startDate
  if (compareKeys(today, trip.startDate) < 0) {
    const days = daysBetween(today, trip.startDate)
    return days === 0 ? { kind: 'today' } : { kind: 'until', days }
  }
  if (compareKeys(today, end) <= 0) return { kind: 'ongoing', day: daysBetween(trip.startDate, today) + 1, total: daysBetween(trip.startDate, end) + 1 }
  return { kind: 'ended', days: daysBetween(end, today) }
}

export function isPastTrip(trip: Pick<Trip, 'status'>): boolean {
  return trip.status === 'Done' || trip.status === 'Cancelled'
}

export function splitTrips<T extends Pick<Trip, 'status' | 'startDate' | 'createdAt'>>(trips: readonly T[]): { upcoming: T[], past: T[] } {
  const upcoming = trips.filter((trip) => !isPastTrip(trip))
  const past = trips.filter(isPastTrip)
  const key = (trip: T) => trip.startDate ?? '9999-12-31'
  upcoming.sort((a, b) => compareKeys(key(a), key(b)) || a.createdAt.localeCompare(b.createdAt))
  past.sort((a, b) => compareKeys(b.startDate ?? '', a.startDate ?? '') || b.createdAt.localeCompare(a.createdAt))
  return { upcoming, past }
}

export function tripStatusTone(status: TripStatus): 'neutral' | 'success' | 'warning' | 'danger' {
  switch (status) {
    case 'Booked': return 'success'
    case 'Ongoing': return 'success'
    case 'Cancelled': return 'danger'
    case 'Planning': return 'warning'
    default: return 'neutral'
  }
}

export function isParticipant(trip: Pick<Trip, 'participants'>, userId: string | null | undefined): boolean {
  return !!userId && trip.participants.some((person) => person.userId === userId)
}

/* ---------- trip form ---------- */

export interface TripFormState {
  name: string
  destination: string
  startDate: string
  endDate: string
  description: string
  budget: string
  currency: string
  status: TripStatus
}

export type TripFormField = 'name' | 'destination' | 'startDate' | 'endDate' | 'description' | 'budget' | 'currency'
export type TripFormErrors = Partial<Record<TripFormField, string>>

const chars = (value: string) => Array.from(value).length

export function defaultTripForm(currency = 'EUR'): TripFormState {
  return { name: '', destination: '', startDate: '', endDate: '', description: '', budget: '', currency, status: 'Planning' }
}

export function tripToForm(trip: Trip, locale: string): TripFormState {
  return {
    name: trip.name,
    destination: trip.destination ?? '',
    startDate: trip.startDate ?? '',
    endDate: trip.endDate ?? '',
    description: trip.description ?? '',
    budget: trip.budgetCents === null ? '' : formatAmountInput(trip.budgetCents, trip.currency, locale),
    currency: trip.currency,
    status: trip.status === 'Booked' ? 'Booked' : 'Planning',
  }
}

export function validateTripForm(form: TripFormState, locale: string): TripFormErrors {
  const errors: TripFormErrors = {}
  const name = form.name.trim()
  if (!name) errors.name = 'trips.form.validation.nameRequired'
  else if (chars(name) > maxTripName) errors.name = 'trips.form.validation.nameTooLong'
  if (chars(form.destination.trim()) > maxTripDestination) errors.destination = 'trips.form.validation.destinationTooLong'
  if (chars(form.description.trim()) > maxTripDescription) errors.description = 'trips.form.validation.descriptionTooLong'
  if (form.startDate && !isDateKey(form.startDate)) errors.startDate = 'trips.form.validation.dateInvalid'
  if (form.endDate && !isDateKey(form.endDate)) errors.endDate = 'trips.form.validation.dateInvalid'
  if (!errors.startDate && !errors.endDate) {
    if (form.endDate && !form.startDate) errors.startDate = 'trips.form.validation.startRequired'
    else if (form.startDate && form.endDate) {
      const length = daysBetween(form.startDate, form.endDate) + 1
      if (length < 1) errors.endDate = 'trips.form.validation.endBeforeStart'
      else if (length > maxTripDays) errors.endDate = 'trips.form.validation.tooLong'
    }
  }
  if (form.budget.trim() && parseAmount(form.budget.trim(), locale, form.currency) === null) errors.budget = 'trips.form.validation.budgetInvalid'
  if (!isSupportedCurrency(form.currency)) errors.currency = 'trips.form.validation.currencyInvalid'
  return errors
}

export function buildTripBody(form: TripFormState, locale: string, includeStatus: boolean): TripBody {
  const destination = form.destination.trim()
  const description = form.description.trim()
  const budgetText = form.budget.trim()
  const startDate = form.startDate || null
  return {
    name: form.name.trim(),
    destination: destination || null,
    startDate,
    endDate: startDate ? (form.endDate || startDate) : null,
    description: description || null,
    budgetCents: budgetText ? parseAmount(budgetText, locale, form.currency) : null,
    currency: form.currency,
    ...(includeStatus ? { status: form.status } : {}),
  }
}

export function mapTripServerFields(fields: Record<string, string>): TripFormErrors {
  const aliases: Record<string, TripFormField> = {
    name: 'name', destination: 'destination', startDate: 'startDate', endDate: 'endDate', description: 'description', budgetCents: 'budget', currency: 'currency',
  }
  const mapped: TripFormErrors = {}
  for (const [name, message] of Object.entries(fields)) {
    const slot = aliases[name]
    if (slot) mapped[slot] ??= message
  }
  return mapped
}

export const supportedCurrencies: readonly string[] = currencyCodes

/* ---------- itinerary ---------- */

export const itineraryIconPaths: Record<ItineraryKind, string> = {
  Activity: 'M12 3l2.6 5.6 6 .8-4.4 4.2 1.1 6L12 16.7 6.7 19.6l1.1-6L3.4 9.4l6-.8z',
  Transport: 'M5 16V8a3 3 0 013-3h8a3 3 0 013 3v8M5 12h14M8 19l-1 2M16 19l1 2M8 16h.01M16 16h.01',
  Stay: 'M3 20V8M3 14h18v6M21 14v-2a3 3 0 00-3-3h-7v5M7 11h.01',
  Food: 'M6 3v8a2 2 0 002 2v8M10 3v8M8 3v8M16 21V3c-2 2-3 5-3 8h3',
  Other: 'M12 5v14M5 12h14',
}

export const bookingIconPaths: Record<BookingKind, string> = {
  Flight: 'M3 13l18-8-5 15-4-6-6-1zM12 14l4-5',
  Train: 'M7 3h10a2 2 0 012 2v10a3 3 0 01-3 3H8a3 3 0 01-3-3V5a2 2 0 012-2zM5 11h14M8 18l-2 3M16 18l2 3M9 15h.01M15 15h.01',
  Hotel: itineraryIconPaths.Stay,
  Car: 'M4 15v-3l2-5h12l2 5v3M4 15h16v3H4zM7 18v2M17 18v2M7 12h.01M17 12h.01',
  Activity: itineraryIconPaths.Activity,
  Other: itineraryIconPaths.Other,
}

const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/

/** Accepts "H:mm" and "HH:mm" and returns the canonical "HH:mm" (or null). */
export function normalizeTime(value: string): string | null {
  const match = /^(\d{1,2}):(\d{2})$/.exec(value.trim())
  if (!match) return null
  const canonical = `${match[1]!.padStart(2, '0')}:${match[2]}`
  return timePattern.test(canonical) ? canonical : null
}

export function mergeDays(tripDays: readonly string[], received: readonly ItineraryDay[]): ItineraryDay[] {
  const byDay = new Map<string, ItineraryItem[]>()
  for (const day of tripDays) byDay.set(day, [])
  for (const day of received) byDay.set(day.day, [...(byDay.get(day.day) ?? []), ...day.items])
  return [...byDay.entries()]
    .sort(([a], [b]) => compareKeys(a, b))
    .map(([day, items]) => ({ day, items: sortDayItems(items) }))
}

export function sortDayItems(items: readonly ItineraryItem[]): ItineraryItem[] {
  return [...items].sort((a, b) => (a.startTime ?? '99:99').localeCompare(b.startTime ?? '99:99') || a.position - b.position)
}

export function itemTimes(item: Pick<ItineraryItem, 'startTime' | 'endTime'>): string {
  if (!item.startTime) return ''
  return item.endTime ? `${item.startTime} - ${item.endTime}` : item.startTime
}

export interface ItineraryFormState {
  day: string
  startTime: string
  endTime: string
  title: string
  location: string
  notes: string
  url: string
  kind: ItineraryKind
}

export type ItineraryFormField = 'day' | 'startTime' | 'endTime' | 'title' | 'location' | 'notes' | 'url'
export type ItineraryFormErrors = Partial<Record<ItineraryFormField, string>>

export function emptyItineraryForm(day = '', kind: ItineraryKind = 'Activity'): ItineraryFormState {
  return { day, startTime: '', endTime: '', title: '', location: '', notes: '', url: '', kind }
}

export function itineraryToForm(item: ItineraryItem): ItineraryFormState {
  return {
    day: item.day,
    startTime: item.startTime ?? '',
    endTime: item.endTime ?? '',
    title: item.title,
    location: item.location ?? '',
    notes: item.notes ?? '',
    url: item.url ?? '',
    kind: item.kind,
  }
}

export function validateItineraryForm(form: ItineraryFormState, range: { startDate: string | null, endDate: string | null } | null = null): ItineraryFormErrors {
  const errors: ItineraryFormErrors = {}
  const title = form.title.trim()
  if (!title) errors.title = 'trips.itinerary.validation.titleRequired'
  else if (chars(title) > maxItineraryTitle) errors.title = 'trips.itinerary.validation.titleTooLong'
  if (!isDateKey(form.day)) errors.day = 'trips.itinerary.validation.dayInvalid'
  else if (range?.startDate && range.endDate && (compareKeys(form.day, range.startDate) < 0 || compareKeys(form.day, range.endDate) > 0)) errors.day = 'trips.itinerary.validation.dayOutside'
  const start = form.startTime.trim() ? normalizeTime(form.startTime) : null
  const end = form.endTime.trim() ? normalizeTime(form.endTime) : null
  if (form.startTime.trim() && !start) errors.startTime = 'trips.itinerary.validation.timeInvalid'
  if (form.endTime.trim() && !end) errors.endTime = 'trips.itinerary.validation.timeInvalid'
  if (end && !form.startTime.trim()) errors.endTime = 'trips.itinerary.validation.endNeedsStart'
  else if (start && end && end < start) errors.endTime = 'trips.itinerary.validation.endBeforeStart'
  if (chars(form.location.trim()) > maxItineraryLocation) errors.location = 'trips.itinerary.validation.locationTooLong'
  if (chars(form.notes.trim()) > maxItineraryNotes) errors.notes = 'trips.itinerary.validation.notesTooLong'
  const url = form.url.trim()
  if (url && !safeHttpsUrl(url)) errors.url = 'trips.itinerary.validation.urlInvalid'
  return errors
}

export function buildItineraryBody(form: ItineraryFormState) {
  return {
    day: form.day,
    startTime: form.startTime.trim() ? normalizeTime(form.startTime) : null,
    endTime: form.endTime.trim() ? normalizeTime(form.endTime) : null,
    title: form.title.trim(),
    location: form.location.trim() || null,
    notes: form.notes.trim() || null,
    url: form.url.trim() || null,
    kind: form.kind,
  }
}

export function mapItineraryServerFields(fields: Record<string, string>): ItineraryFormErrors {
  const mapped: ItineraryFormErrors = {}
  for (const name of ['day', 'startTime', 'endTime', 'title', 'location', 'notes', 'url'] as const) {
    if (fields[name]) mapped[name] = fields[name]
  }
  return mapped
}

/* ---------- bookings ---------- */

export interface BookingFormState {
  kind: BookingKind
  title: string
  provider: string
  confirmationCode: string
  startsAt: string
  endsAt: string
  location: string
  url: string
  cost: string
  currency: string
  paidByUserId: string
  notes: string
  status: BookingStatus
}

export type BookingFormField = 'title' | 'provider' | 'confirmationCode' | 'startsAt' | 'endsAt' | 'location' | 'url' | 'cost' | 'notes'
export type BookingFormErrors = Partial<Record<BookingFormField, string>>

export function emptyBookingForm(currency = 'EUR'): BookingFormState {
  return {
    kind: 'Hotel', title: '', provider: '', confirmationCode: '', startsAt: '', endsAt: '', location: '', url: '',
    cost: '', currency, paidByUserId: '', notes: '', status: 'Idea',
  }
}

export function bookingToForm(booking: Booking, locale: string, zone = localTimeZone()): BookingFormState {
  return {
    kind: booking.kind,
    title: booking.title,
    provider: booking.provider ?? '',
    confirmationCode: booking.confirmationCode ?? '',
    startsAt: booking.startsAt ? utcToZonedWall(booking.startsAt, zone) : '',
    endsAt: booking.endsAt ? utcToZonedWall(booking.endsAt, zone) : '',
    location: booking.location ?? '',
    url: booking.url ?? '',
    cost: booking.costCents === null ? '' : formatAmountInput(booking.costCents, booking.currency, locale),
    currency: booking.currency,
    paidByUserId: booking.paidBy?.userId ?? '',
    notes: booking.notes ?? '',
    status: booking.status,
  }
}

export function validateBookingForm(form: BookingFormState, locale: string, zone = localTimeZone()): BookingFormErrors {
  const errors: BookingFormErrors = {}
  const title = form.title.trim()
  if (!title) errors.title = 'trips.bookings.validation.titleRequired'
  else if (chars(title) > maxBookingTitle) errors.title = 'trips.bookings.validation.titleTooLong'
  if (chars(form.provider.trim()) > 100) errors.provider = 'trips.bookings.validation.providerTooLong'
  if (chars(form.confirmationCode.trim()) > maxBookingCode) errors.confirmationCode = 'trips.bookings.validation.codeTooLong'
  if (chars(form.location.trim()) > 150) errors.location = 'trips.bookings.validation.locationTooLong'
  if (chars(form.notes.trim()) > maxBookingNotes) errors.notes = 'trips.bookings.validation.notesTooLong'
  const url = form.url.trim()
  if (url && !safeHttpsUrl(url)) errors.url = 'trips.bookings.validation.urlInvalid'
  const start = form.startsAt ? zonedWallToUtc(form.startsAt, zone) : null
  const end = form.endsAt ? zonedWallToUtc(form.endsAt, zone) : null
  if (form.startsAt && !start) errors.startsAt = 'trips.bookings.validation.dateInvalid'
  if (form.endsAt && !end) errors.endsAt = 'trips.bookings.validation.dateInvalid'
  if (start && end && end < start) errors.endsAt = 'trips.bookings.validation.endBeforeStart'
  if (form.cost.trim() && parseAmount(form.cost.trim(), locale, form.currency) === null) errors.cost = 'trips.bookings.validation.costInvalid'
  return errors
}

export function buildBookingBody(form: BookingFormState, locale: string, zone = localTimeZone()) {
  const cost = form.cost.trim() ? parseAmount(form.cost.trim(), locale, form.currency) : null
  return {
    kind: form.kind,
    title: form.title.trim(),
    provider: form.provider.trim() || null,
    confirmationCode: form.confirmationCode.trim() || null,
    startsAt: form.startsAt ? zonedWallToUtc(form.startsAt, zone) : null,
    endsAt: form.endsAt ? zonedWallToUtc(form.endsAt, zone) : null,
    location: form.location.trim() || null,
    url: form.url.trim() || null,
    costCents: cost,
    currency: form.currency,
    paidByUserId: form.paidByUserId || null,
    notes: form.notes.trim() || null,
    status: form.status,
  }
}

export function mapBookingServerFields(fields: Record<string, string>): BookingFormErrors {
  const aliases: Record<string, BookingFormField> = {
    title: 'title', provider: 'provider', confirmationCode: 'confirmationCode', startsAt: 'startsAt', endsAt: 'endsAt',
    location: 'location', url: 'url', costCents: 'cost', currency: 'cost', notes: 'notes',
  }
  const mapped: BookingFormErrors = {}
  for (const [name, message] of Object.entries(fields)) {
    const slot = aliases[name]
    if (slot) mapped[slot] ??= message
  }
  return mapped
}

/** "••••" plus the last two characters, so a code can be recognised without being read out loud. */
export function maskCode(code: string): string {
  const tail = Array.from(code).slice(-2).join('')
  return `••••${tail}`
}

export function bookingCostText(booking: Pick<Booking, 'costCents' | 'currency'>, locale: string): string {
  return booking.costCents === null ? '' : formatMoney(booking.costCents, booking.currency, locale)
}

export function formatBookingWhen(booking: Pick<Booking, 'startsAt' | 'endsAt'>, locale: string, zone = localTimeZone()): string {
  if (!booking.startsAt) return ''
  const format = new Intl.DateTimeFormat(locale, { timeZone: zone, dateStyle: 'medium', timeStyle: 'short' })
  const start = Date.parse(booking.startsAt)
  if (!booking.endsAt) return format.format(start)
  return format.formatRange(start, Date.parse(booking.endsAt))
}

/* ---------- budget ---------- */

export interface BudgetProgress {
  percent: number
  over: boolean
  remainingCents: number | null
  overCents: number
}

export function budgetProgress(spentCents: number, budgetCents: number | null): BudgetProgress {
  if (budgetCents === null || budgetCents <= 0) return { percent: 0, over: false, remainingCents: budgetCents === null ? null : budgetCents - spentCents, overCents: 0 }
  const over = spentCents > budgetCents
  return {
    percent: Math.max(0, Math.min(100, Math.round((spentCents / budgetCents) * 100))),
    over,
    remainingCents: budgetCents - spentCents,
    overCents: over ? spentCents - budgetCents : 0,
  }
}

export function normalizeBudget(raw: Partial<BudgetSummary> | null | undefined): BudgetSummary {
  const spent = raw?.spentCents ?? 0
  const budget = raw?.budgetCents ?? null
  return {
    budgetCents: budget,
    spentCents: spent,
    byKind: [...(raw?.byKind ?? [])].sort((a, b) => b.cents - a.cents),
    byPerson: [...(raw?.byPerson ?? [])].sort((a, b) => b.paidCents - a.paidCents),
    remainingCents: raw?.remainingCents ?? (budget === null ? null : budget - spent),
  }
}

/** Width of a share bar in percent relative to the largest value (so the biggest bar fills the row). */
export function shareOfMax(value: number, values: readonly number[]): number {
  const max = Math.max(0, ...values)
  return max <= 0 ? 0 : Math.round((value / max) * 100)
}

/* ---------- packing ---------- */

export interface PackingList {
  id: string
  title: string
  itemCount: number
  doneCount: number
  tripId?: string | null
}

export function normalizePacking(raw: unknown): PackingList[] {
  const source = Array.isArray(raw) ? raw : (raw as { items?: unknown, lists?: unknown } | null)?.items ?? (raw as { lists?: unknown } | null)?.lists ?? []
  if (!Array.isArray(source)) return []
  return source.map((entry: { id: string, title: string, itemCount?: number, doneCount?: number, items?: { done: boolean }[], tripId?: string | null }) => ({
    id: entry.id,
    title: entry.title,
    itemCount: entry.itemCount ?? entry.items?.length ?? 0,
    doneCount: entry.doneCount ?? entry.items?.filter((item) => item.done).length ?? 0,
    tripId: entry.tripId ?? null,
  }))
}

/* ---------- errors ---------- */

const errorKeys: Record<string, string> = {
  limit_reached: 'trips.errors.limitReached',
  already_shared: 'trips.errors.alreadyShared',
  space_archived: 'trips.errors.spaceArchived',
  module_disabled: 'trips.errors.moduleDisabled',
  trip_cancelled: 'trips.errors.tripCancelled',
}

export function tripErrorKey(error: { status: number, code?: string }, fallback = 'trips.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'trips.errors.forbidden'
  if (error.status === 404) return 'trips.errors.notFound'
  return fallback
}

export function hasTripErrors(errors: object): boolean {
  return Object.keys(errors).length > 0
}
