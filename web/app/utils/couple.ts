import type { CalendarItem } from './calendar'
import { isRealDateKey } from './calendar'
import { zonedWallToUtc } from './events'
import type { FeedAuthor } from './feed'
import { parseAmount } from './money'

export const timelineKinds = ['Moment', 'Trip', 'Milestone', 'Photo', 'Note'] as const
export type TimelineKind = (typeof timelineKinds)[number]
export const noteVisibilities = ['Mine', 'Shared'] as const
export type NoteVisibility = (typeof noteVisibilities)[number]
export const dateNightStatuses = ['Idea', 'Planned', 'Done'] as const
export type DateNightStatus = (typeof dateNightStatuses)[number]

export const maxNickname = 40
export const maxEntryTitle = 100
export const maxEntryBody = 2000
export const maxEntryPhotos = 10
export const maxNoteTitle = 80
export const maxNoteBody = 5000
export const maxIdeaTitle = 100
export const maxIdeaNotes = 1000
export const maxIdeaLocation = 200
export const maxCostCents = 1_000_000_00
export const defaultDurationMinutes = 120

export interface Milestone {
  key: string
  label: string
  date: string
  daysFromStart: number | null
  reached: boolean
  daysUntil: number | null
}

export interface NextAnniversary {
  date: string
  years: number
  daysUntil: number
}

export interface RelationshipInfo {
  startDate: string | null
  nickname: string | null
  milestones: Milestone[]
  nextAnniversary: NextAnniversary | null
  daysTogether: number | null
  partner?: FeedAuthor | null
}

export interface TimelineEntry {
  id: string
  spaceId: string
  title: string
  body: string | null
  date: string
  kind: TimelineKind
  mediaItemIds: string[]
  createdBy: FeedAuthor
  createdAt: string
  updatedAt: string | null
  canManage: boolean
}

export interface TimelineMilestoneItem {
  type: 'milestone'
  key?: string
  label: string
  date: string
}

export type TimelineRow =
  | { kind: 'entry', id: string, date: string, entry: TimelineEntry }
  | { kind: 'milestone', id: string, date: string, label: string }

export interface PrivateNote {
  id: string
  title: string | null
  body: string
  visibility: NoteVisibility
  createdAt: string
  updatedAt: string | null
  /** optional hints from the server; absent means "derive from visibility" */
  isMine?: boolean
  author?: FeedAuthor | null
}

export interface DateNightIdea {
  id: string
  title: string
  notes: string | null
  location: string | null
  estimatedCostCents: number | null
  status: DateNightStatus
  plannedFor: string | null
  eventId: string | null
  createdBy: FeedAuthor
  createdAt: string
  rating: number | null
}

export interface CoupleOverview {
  info: RelationshipInfo
  upcoming: CalendarItem[]
  recentTimeline: TimelineEntry[]
  dateNightIdeasCount: number
  plannedDateNight: DateNightIdea | null
  lastDateNightAt: string | null
  sharedNotesCount: number
}

/* ---------- milestones ---------- */

export type MilestoneLabel = { key: 'couple.milestone.days' | 'couple.milestone.years', count: number } | { key: null, text: string }

export function milestoneLabel(milestone: Pick<Milestone, 'key' | 'label' | 'daysFromStart'>): MilestoneLabel {
  const days = /^days?[-_:]?(\d+)$/i.exec(milestone.key)
  if (days) return { key: 'couple.milestone.days', count: Number(days[1]) }
  const years = /^(?:years?|anniversary)[-_:]?(\d+)$/i.exec(milestone.key)
  if (years) return { key: 'couple.milestone.years', count: Number(years[1]) }
  return { key: null, text: milestone.label }
}

export type Countdown = { kind: 'today' } | { kind: 'tomorrow' } | { kind: 'days', count: number } | { kind: 'past', count: number }

export function countdown(daysUntil: number | null | undefined): Countdown | null {
  if (daysUntil === null || daysUntil === undefined || !Number.isFinite(daysUntil)) return null
  if (daysUntil < 0) return { kind: 'past', count: Math.abs(Math.floor(daysUntil)) }
  if (daysUntil === 0) return { kind: 'today' }
  if (daysUntil === 1) return { kind: 'tomorrow' }
  return { kind: 'days', count: Math.floor(daysUntil) }
}

export function upcomingMilestones(info: Pick<RelationshipInfo, 'milestones'>, limit = 3): Milestone[] {
  return info.milestones
    .filter((milestone) => !milestone.reached && milestone.daysUntil !== null)
    .sort((a, b) => (a.daysUntil ?? 0) - (b.daysUntil ?? 0))
    .slice(0, limit)
}

export function reachedMilestones(info: Pick<RelationshipInfo, 'milestones'>): Milestone[] {
  return info.milestones
    .filter((milestone) => milestone.reached)
    .sort((a, b) => (a.date < b.date ? 1 : a.date > b.date ? -1 : 0))
}

export function nextMilestone(info: Pick<RelationshipInfo, 'milestones'>): Milestone | null {
  return upcomingMilestones(info, 1)[0] ?? null
}

export function normalizeInfo(raw: Partial<RelationshipInfo> | null | undefined): RelationshipInfo {
  return {
    startDate: raw?.startDate ?? null,
    nickname: raw?.nickname ?? null,
    milestones: Array.isArray(raw?.milestones) ? raw.milestones : [],
    nextAnniversary: raw?.nextAnniversary ?? null,
    daysTogether: raw?.daysTogether ?? null,
    partner: raw?.partner ?? null,
  }
}

export function normalizeOverview(raw: Partial<CoupleOverview> | null | undefined): CoupleOverview {
  return {
    info: normalizeInfo(raw?.info),
    upcoming: Array.isArray(raw?.upcoming) ? raw.upcoming : [],
    recentTimeline: Array.isArray(raw?.recentTimeline) ? raw.recentTimeline : [],
    dateNightIdeasCount: raw?.dateNightIdeasCount ?? 0,
    plannedDateNight: raw?.plannedDateNight ?? null,
    lastDateNightAt: raw?.lastDateNightAt ?? null,
    sharedNotesCount: raw?.sharedNotesCount ?? 0,
  }
}

/** Names of the two partners for a header; falls back to nothing when the partner left. */
export function coupleTitle(info: Pick<RelationshipInfo, 'nickname' | 'partner'>, myName: string): string {
  const nickname = info.nickname?.trim()
  if (nickname) return nickname
  const partner = info.partner?.displayName?.trim()
  return partner ? `${myName} & ${partner}` : myName
}

/* ---------- info form ---------- */

export type FormIssue = 'required' | 'tooLong' | 'invalid' | 'future' | 'range'

export interface InfoFormState {
  startDate: string
  nickname: string
}

export function infoToForm(info: Pick<RelationshipInfo, 'startDate' | 'nickname'>): InfoFormState {
  return { startDate: info.startDate ?? '', nickname: info.nickname ?? '' }
}

export function validateInfoForm(form: InfoFormState, today: string): Partial<Record<keyof InfoFormState, FormIssue>> {
  const issues: Partial<Record<keyof InfoFormState, FormIssue>> = {}
  if (form.startDate) {
    if (!isRealDateKey(form.startDate)) issues.startDate = 'invalid'
    else if (form.startDate > today) issues.startDate = 'future'
  }
  if (Array.from(form.nickname.trim()).length > maxNickname) issues.nickname = 'tooLong'
  return issues
}

export function buildInfoBody(form: InfoFormState): { startDate: string | null, nickname: string | null } {
  return { startDate: form.startDate || null, nickname: form.nickname.trim() || null }
}

/* ---------- timeline ---------- */

export interface EntryFormState {
  title: string
  body: string
  date: string
  kind: TimelineKind
  mediaItemIds: string[]
}

export function defaultEntryForm(today: string): EntryFormState {
  return { title: '', body: '', date: today, kind: 'Moment', mediaItemIds: [] }
}

export function entryToForm(entry: TimelineEntry): EntryFormState {
  return { title: entry.title, body: entry.body ?? '', date: entry.date, kind: entry.kind, mediaItemIds: [...entry.mediaItemIds] }
}

export function validateEntryForm(form: EntryFormState): Partial<Record<keyof EntryFormState, FormIssue>> {
  const issues: Partial<Record<keyof EntryFormState, FormIssue>> = {}
  const title = form.title.trim()
  if (!title) issues.title = 'required'
  else if (Array.from(title).length > maxEntryTitle) issues.title = 'tooLong'
  if (Array.from(form.body.trim()).length > maxEntryBody) issues.body = 'tooLong'
  if (!form.date) issues.date = 'required'
  else if (!isRealDateKey(form.date)) issues.date = 'invalid'
  if (form.mediaItemIds.length > maxEntryPhotos) issues.mediaItemIds = 'range'
  return issues
}

export function buildEntryBody(form: EntryFormState) {
  return { title: form.title.trim(), body: form.body.trim() || null, date: form.date, kind: form.kind, mediaItemIds: [...form.mediaItemIds] }
}

export function toggleMedia(ids: readonly string[], id: string): string[] {
  if (ids.includes(id)) return ids.filter((existing) => existing !== id)
  return ids.length >= maxEntryPhotos ? [...ids] : [...ids, id]
}

/** Accepts both entry rows and merged `{type: 'milestone' | 'entry'}` rows; newest first. */
export function normalizeTimeline(items: readonly unknown[]): TimelineRow[] {
  const rows: TimelineRow[] = []
  for (const raw of items) {
    const item = raw as Record<string, unknown>
    if (item?.type === 'milestone') {
      const date = String(item.date ?? '')
      const key = String(item.key ?? item.label ?? date)
      rows.push({ kind: 'milestone', id: `milestone:${key}`, date, label: String(item.label ?? '') })
      continue
    }
    const entry = ((item?.entry as TimelineEntry | undefined) ?? (item as unknown as TimelineEntry))
    if (!entry?.id) continue
    rows.push({ kind: 'entry', id: entry.id, date: entry.date, entry: { ...entry, mediaItemIds: entry.mediaItemIds ?? [] } })
  }
  return sortTimeline(rows)
}

export function sortTimeline(rows: readonly TimelineRow[]): TimelineRow[] {
  return [...rows].sort((a, b) => {
    if (a.date !== b.date) return a.date < b.date ? 1 : -1
    if (a.kind !== b.kind) return a.kind === 'milestone' ? -1 : 1
    return 0
  })
}

export function groupByYear(rows: readonly TimelineRow[]): { year: string, rows: TimelineRow[] }[] {
  const groups: { year: string, rows: TimelineRow[] }[] = []
  for (const row of rows) {
    const year = row.date.slice(0, 4)
    const last = groups.at(-1)
    if (last && last.year === year) last.rows.push(row)
    else groups.push({ year, rows: [row] })
  }
  return groups
}

/* ---------- notes ---------- */

export interface NoteFormState {
  title: string
  body: string
  visibility: NoteVisibility
}

export const defaultNoteForm = (): NoteFormState => ({ title: '', body: '', visibility: 'Mine' })

export function noteToForm(note: PrivateNote): NoteFormState {
  return { title: note.title ?? '', body: note.body, visibility: note.visibility }
}

export function validateNoteForm(form: NoteFormState): Partial<Record<keyof NoteFormState, FormIssue>> {
  const issues: Partial<Record<keyof NoteFormState, FormIssue>> = {}
  if (Array.from(form.title.trim()).length > maxNoteTitle) issues.title = 'tooLong'
  const body = form.body.trim()
  if (!body) issues.body = 'required'
  else if (Array.from(body).length > maxNoteBody) issues.body = 'tooLong'
  return issues
}

export function buildNoteBody(form: NoteFormState) {
  return { title: form.title.trim() || null, body: form.body.trim(), visibility: form.visibility }
}

export const isMineNote = (note: PrivateNote) => note.isMine ?? note.visibility === 'Mine'

export type NotesTab = 'mine' | 'shared'

export function notesForTab(notes: readonly PrivateNote[], tab: NotesTab): PrivateNote[] {
  return notes.filter((note) => (tab === 'mine' ? isMineNote(note) : note.visibility === 'Shared'))
}

/** Sharing is the only direction that needs a confirmation: it cannot be undone for what the partner already read. */
export const needsShareConfirmation = (from: NoteVisibility | null, to: NoteVisibility) => to === 'Shared' && from !== 'Shared'

/* ---------- date nights ---------- */

export interface IdeaFormState {
  title: string
  notes: string
  location: string
  cost: string
}

export const defaultIdeaForm = (): IdeaFormState => ({ title: '', notes: '', location: '', cost: '' })

export function validateIdeaForm(form: IdeaFormState, locale: string, currency = 'EUR'): Partial<Record<keyof IdeaFormState, FormIssue>> {
  const issues: Partial<Record<keyof IdeaFormState, FormIssue>> = {}
  const title = form.title.trim()
  if (!title) issues.title = 'required'
  else if (Array.from(title).length > maxIdeaTitle) issues.title = 'tooLong'
  if (Array.from(form.notes.trim()).length > maxIdeaNotes) issues.notes = 'tooLong'
  if (Array.from(form.location.trim()).length > maxIdeaLocation) issues.location = 'tooLong'
  if (form.cost.trim()) {
    const cents = parseAmount(form.cost, locale, currency)
    if (cents === null || cents < 0 || cents > maxCostCents) issues.cost = 'invalid'
  }
  return issues
}

export function buildIdeaBody(form: IdeaFormState, locale: string, currency = 'EUR') {
  return {
    title: form.title.trim(),
    notes: form.notes.trim() || null,
    location: form.location.trim() || null,
    estimatedCostCents: form.cost.trim() ? parseAmount(form.cost, locale, currency) : null,
  }
}

export interface PlanFormState {
  start: string
  timeZone: string
  durationMinutes: string
}

export function validatePlanForm(form: PlanFormState): Partial<Record<keyof PlanFormState, FormIssue>> {
  const issues: Partial<Record<keyof PlanFormState, FormIssue>> = {}
  if (!form.start) issues.start = 'required'
  else if (!zonedWallToUtc(form.start, form.timeZone || 'UTC')) issues.start = 'invalid'
  if (!form.timeZone) issues.timeZone = 'required'
  const rawMinutes = String(form.durationMinutes ?? '').trim()
  if (rawMinutes) {
    const minutes = Number(rawMinutes)
    if (!Number.isInteger(minutes) || minutes < 15 || minutes > 24 * 60) issues.durationMinutes = 'range'
  }
  return issues
}

export function buildPlanBody(form: PlanFormState): { startsAt: string, timeZone: string, durationMinutes?: number } {
  const startsAt = zonedWallToUtc(form.start, form.timeZone)!
  const rawMinutes = String(form.durationMinutes ?? '').trim()
  const minutes = rawMinutes ? Number(rawMinutes) : null
  return { startsAt, timeZone: form.timeZone, ...(minutes ? { durationMinutes: minutes } : {}) }
}

export const ratingOptions = [1, 2, 3, 4, 5] as const

export function ideasByStatus(ideas: readonly DateNightIdea[]): Record<DateNightStatus, DateNightIdea[]> {
  const grouped: Record<DateNightStatus, DateNightIdea[]> = { Planned: [], Idea: [], Done: [] }
  for (const idea of ideas) grouped[idea.status]?.push(idea)
  grouped.Planned.sort((a, b) => (a.plannedFor ?? '').localeCompare(b.plannedFor ?? ''))
  return grouped
}

/* ---------- misc ---------- */

export function listOf<T>(response: T[] | { items: T[] } | null | undefined): T[] {
  if (Array.isArray(response)) return response
  return Array.isArray(response?.items) ? response.items : []
}

const errorKeys: Record<string, string> = {
  module_disabled: 'couple.errors.notCouple',
  space_archived: 'couple.errors.archived',
  couple_full: 'couple.errors.full',
  already_in_couple: 'couple.errors.alreadyInCouple',
  forbidden: 'couple.errors.forbidden',
  not_found: 'couple.errors.notFound',
}

export function coupleErrorKey(error: { status: number, code?: string }, fallback = 'couple.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'couple.errors.forbidden'
  if (error.status === 404) return 'couple.errors.notFound'
  if (error.status === 409) return 'couple.errors.archived'
  return fallback
}

export function issueKey(issue: FormIssue | undefined): string {
  return issue ? `couple.issues.${issue}` : ''
}

export function isArchivedSpace(space: { status?: string | null } | null | undefined): boolean {
  return space?.status === 'Archived'
}
