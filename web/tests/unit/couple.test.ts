import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  buildEntryBody,
  buildIdeaBody,
  buildInfoBody,
  buildNoteBody,
  buildPlanBody,
  coupleErrorKey,
  coupleTitle,
  countdown,
  groupByYear,
  ideasByStatus,
  isArchivedSpace,
  isMineNote,
  listOf,
  milestoneLabel,
  needsShareConfirmation,
  nextMilestone,
  normalizeInfo,
  normalizeOverview,
  normalizeTimeline,
  notesForTab,
  reachedMilestones,
  toggleMedia,
  upcomingMilestones,
  validateEntryForm,
  validateIdeaForm,
  validateInfoForm,
  validateNoteForm,
  validatePlanForm,
} from '../../app/utils/couple'
import type { DateNightIdea, Milestone, PrivateNote, TimelineEntry } from '../../app/utils/couple'

function keys(value: unknown, prefix = ''): string[] {
  if (!value || typeof value !== 'object') return [prefix]
  return Object.entries(value).flatMap(([key, child]) => keys(child, prefix ? `${prefix}.${key}` : key))
}

const milestone = (key: string, date: string, reached: boolean, daysUntil: number | null): Milestone => ({ key, label: key, date, daysFromStart: null, reached, daysUntil })

describe('milestones', () => {
  it('formats day and year milestones from their key and falls back to the server label', () => {
    expect(milestoneLabel({ key: 'days-100', label: '100 days', daysFromStart: 100 })).toEqual({ key: 'couple.milestone.days', count: 100 })
    expect(milestoneLabel({ key: 'days_1000', label: 'x', daysFromStart: 1000 })).toEqual({ key: 'couple.milestone.days', count: 1000 })
    expect(milestoneLabel({ key: 'years-2', label: '2 years', daysFromStart: 730 })).toEqual({ key: 'couple.milestone.years', count: 2 })
    expect(milestoneLabel({ key: 'custom', label: 'Our day', daysFromStart: null })).toEqual({ key: null, text: 'Our day' })
  })

  it('describes countdowns', () => {
    expect(countdown(null)).toBeNull()
    expect(countdown(0)).toEqual({ kind: 'today' })
    expect(countdown(1)).toEqual({ kind: 'tomorrow' })
    expect(countdown(12)).toEqual({ kind: 'days', count: 12 })
    expect(countdown(-3)).toEqual({ kind: 'past', count: 3 })
  })

  it('picks the next, upcoming and reached milestones', () => {
    const info = {
      milestones: [
        milestone('days-500', '2027-03-01', false, 200),
        milestone('days-100', '2026-04-10', true, null),
        milestone('days-365', '2026-12-05', false, 3),
        milestone('days-200', '2026-07-19', true, null),
        milestone('days-1000', '2028-01-01', false, 400),
        milestone('days-2000', '2031-01-01', false, null),
      ],
    }
    expect(nextMilestone(info)?.key).toBe('days-365')
    expect(upcomingMilestones(info).map((m) => m.key)).toEqual(['days-365', 'days-500', 'days-1000'])
    expect(reachedMilestones(info).map((m) => m.key)).toEqual(['days-200', 'days-100'])
    expect(nextMilestone({ milestones: [] })).toBeNull()
  })

  it('normalizes partial responses', () => {
    expect(normalizeInfo(null)).toMatchObject({ startDate: null, nickname: null, milestones: [], daysTogether: null })
    const overview = normalizeOverview({ sharedNotesCount: 2 })
    expect(overview.upcoming).toEqual([])
    expect(overview.recentTimeline).toEqual([])
    expect(overview.sharedNotesCount).toBe(2)
    expect(overview.plannedDateNight).toBeNull()
  })

  it('builds a neutral title', () => {
    expect(coupleTitle({ nickname: ' Us two ', partner: null }, 'Jamie')).toBe('Us two')
    expect(coupleTitle({ nickname: null, partner: { userId: 'p', displayName: 'Alex', hasAvatar: false } }, 'Jamie')).toBe('Jamie & Alex')
    expect(coupleTitle({ nickname: null, partner: null }, 'Jamie')).toBe('Jamie')
  })
})

describe('relationship form', () => {
  it('rejects future and malformed dates and long nicknames', () => {
    expect(validateInfoForm({ startDate: '', nickname: '' }, '2026-07-15')).toEqual({})
    expect(validateInfoForm({ startDate: '2026-07-16', nickname: '' }, '2026-07-15')).toEqual({ startDate: 'future' })
    expect(validateInfoForm({ startDate: '2026-02-30', nickname: '' }, '2026-07-15')).toEqual({ startDate: 'invalid' })
    expect(validateInfoForm({ startDate: '2026-07-15', nickname: 'x'.repeat(41) }, '2026-07-15')).toEqual({ nickname: 'tooLong' })
  })

  it('sends empty values as null so the start date and anniversary can be cleared', () => {
    expect(buildInfoBody({ startDate: '', nickname: '  ' })).toEqual({ startDate: null, nickname: null })
    expect(buildInfoBody({ startDate: '2025-01-01', nickname: ' Us ' })).toEqual({ startDate: '2025-01-01', nickname: 'Us' })
  })
})

describe('timeline', () => {
  const author = { userId: 'u', displayName: 'Alex', hasAvatar: false }
  const entry = (id: string, date: string): TimelineEntry => ({ id, spaceId: 's', title: id, body: null, date, kind: 'Moment', mediaItemIds: [], createdBy: author, createdAt: date, updatedAt: null, canManage: true })

  it('validates entries', () => {
    const base = { title: 'Trip', body: '', date: '2026-05-01', kind: 'Trip' as const, mediaItemIds: [] }
    expect(validateEntryForm(base)).toEqual({})
    expect(validateEntryForm({ ...base, title: ' ' })).toEqual({ title: 'required' })
    expect(validateEntryForm({ ...base, title: 'x'.repeat(101) })).toEqual({ title: 'tooLong' })
    expect(validateEntryForm({ ...base, body: 'x'.repeat(2001) })).toEqual({ body: 'tooLong' })
    expect(validateEntryForm({ ...base, date: '' })).toEqual({ date: 'required' })
    expect(validateEntryForm({ ...base, date: '2026-13-01' })).toEqual({ date: 'invalid' })
    expect(validateEntryForm({ ...base, mediaItemIds: Array.from({ length: 11 }, (_, i) => `m${i}`) })).toEqual({ mediaItemIds: 'range' })
    expect(buildEntryBody({ ...base, title: ' Trip ', body: ' ' })).toEqual({ title: 'Trip', body: null, date: '2026-05-01', kind: 'Trip', mediaItemIds: [] })
  })

  it('toggles photos up to the limit', () => {
    expect(toggleMedia(['a'], 'b')).toEqual(['a', 'b'])
    expect(toggleMedia(['a', 'b'], 'a')).toEqual(['b'])
    const full = Array.from({ length: 10 }, (_, i) => `m${i}`)
    expect(toggleMedia(full, 'extra')).toEqual(full)
  })

  it('merges milestones and entries newest first and groups by year', () => {
    const rows = normalizeTimeline([
      entry('old', '2025-02-01'),
      { type: 'milestone', key: 'days-100', label: '100 days', date: '2026-04-10' },
      { type: 'entry', ...entry('new', '2026-04-10') },
      { type: 'entry', entry: entry('nested', '2026-06-01') },
      { nothing: true },
    ])
    expect(rows.map((row) => row.id)).toEqual(['nested', 'milestone:days-100', 'new', 'old'])
    expect(groupByYear(rows).map((group) => [group.year, group.rows.length])).toEqual([['2026', 3], ['2025', 1]])
  })
})

describe('private notes', () => {
  const note = (id: string, visibility: PrivateNote['visibility'], isMine?: boolean): PrivateNote => ({ id, title: null, body: 'x', visibility, createdAt: '2026-01-01T00:00:00Z', updatedAt: null, isMine })

  it('splits notes over the tabs', () => {
    const notes = [note('mine', 'Mine'), note('mineShared', 'Shared', true), note('theirs', 'Shared', false)]
    expect(notesForTab(notes, 'mine').map((n) => n.id)).toEqual(['mine', 'mineShared'])
    expect(notesForTab(notes, 'shared').map((n) => n.id)).toEqual(['mineShared', 'theirs'])
    expect(isMineNote(note('x', 'Shared', false))).toBe(false)
    expect(isMineNote(note('x', 'Mine'))).toBe(true)
  })

  it('asks for confirmation only when starting to share', () => {
    expect(needsShareConfirmation(null, 'Shared')).toBe(true)
    expect(needsShareConfirmation('Mine', 'Shared')).toBe(true)
    expect(needsShareConfirmation('Shared', 'Shared')).toBe(false)
    expect(needsShareConfirmation('Shared', 'Mine')).toBe(false)
    expect(needsShareConfirmation(null, 'Mine')).toBe(false)
  })

  it('validates notes', () => {
    expect(validateNoteForm({ title: '', body: ' ', visibility: 'Mine' })).toEqual({ body: 'required' })
    expect(validateNoteForm({ title: 'x'.repeat(81), body: 'hi', visibility: 'Mine' })).toEqual({ title: 'tooLong' })
    expect(validateNoteForm({ title: '', body: 'x'.repeat(5001), visibility: 'Mine' })).toEqual({ body: 'tooLong' })
    expect(buildNoteBody({ title: ' ', body: ' hi ', visibility: 'Shared' })).toEqual({ title: null, body: 'hi', visibility: 'Shared' })
  })
})

describe('date nights', () => {
  it('validates ideas and parses the cost', () => {
    expect(validateIdeaForm({ title: '', notes: '', location: '', cost: '' }, 'en-GB')).toEqual({ title: 'required' })
    expect(validateIdeaForm({ title: 'Picnic', notes: '', location: '', cost: 'abc' }, 'en-GB')).toEqual({ cost: 'invalid' })
    expect(buildIdeaBody({ title: ' Picnic ', notes: '', location: 'Park', cost: '12.50' }, 'en-GB')).toEqual({ title: 'Picnic', notes: null, location: 'Park', estimatedCostCents: 1250 })
    expect(buildIdeaBody({ title: 'Picnic', notes: '', location: '', cost: '12,5' }, 'nl-BE').estimatedCostCents).toBe(1250)
  })

  it('converts the planned moment in the chosen zone to UTC', () => {
    const form = { start: '2026-07-20T19:30', timeZone: 'Europe/Brussels', durationMinutes: '90' }
    expect(validatePlanForm(form)).toEqual({})
    expect(buildPlanBody(form)).toEqual({ startsAt: '2026-07-20T17:30:00.000Z', timeZone: 'Europe/Brussels', durationMinutes: 90 })
    expect(buildPlanBody({ ...form, durationMinutes: '' })).not.toHaveProperty('durationMinutes')
    expect(validatePlanForm({ ...form, start: '' })).toEqual({ start: 'required' })
    expect(validatePlanForm({ ...form, durationMinutes: '5' })).toEqual({ durationMinutes: 'range' })
  })

  it('groups ideas by status with planned first by date', () => {
    const idea = (id: string, status: DateNightIdea['status'], plannedFor: string | null = null) => ({ id, status, plannedFor }) as DateNightIdea
    const grouped = ideasByStatus([idea('a', 'Idea'), idea('p2', 'Planned', '2026-08-01T10:00:00Z'), idea('p1', 'Planned', '2026-07-01T10:00:00Z'), idea('d', 'Done')])
    expect(grouped.Planned.map((i) => i.id)).toEqual(['p1', 'p2'])
    expect(grouped.Idea).toHaveLength(1)
    expect(grouped.Done).toHaveLength(1)
  })
})

describe('misc', () => {
  it('reads lists from arrays and pages', () => {
    expect(listOf([1, 2])).toEqual([1, 2])
    expect(listOf({ items: [3] })).toEqual([3])
    expect(listOf(null)).toEqual([])
  })

  it('maps API errors and the archived state', () => {
    expect(coupleErrorKey({ status: 409, code: 'space_archived' })).toBe('couple.errors.archived')
    expect(coupleErrorKey({ status: 404, code: 'module_disabled' })).toBe('couple.errors.notCouple')
    expect(coupleErrorKey({ status: 409, code: 'couple_full' })).toBe('couple.errors.full')
    expect(coupleErrorKey({ status: 403 })).toBe('couple.errors.forbidden')
    expect(coupleErrorKey({ status: 500 }, 'x')).toBe('x')
    expect(isArchivedSpace({ status: 'Archived' })).toBe(true)
    expect(isArchivedSpace({ status: 'Active' })).toBe(false)
    expect(isArchivedSpace(null)).toBe(false)
  })

  it('keeps English and Dutch keys identical, without gendered wording', () => {
    expect(keys(en.couple).sort()).toEqual(keys(nl.couple).sort())
    const text = JSON.stringify(en.couple).toLowerCase()
    for (const word of [' girlfriend', ' boyfriend', ' wife', ' husband', ' he ', ' she ', ' his ', ' her ']) expect(text).not.toContain(word)
    expect(en.notificationSettings.categories).toHaveProperty('couple')
    expect(nl.notificationSettings.categories).toHaveProperty('couple')
  })
})
