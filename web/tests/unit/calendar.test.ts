import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  absoluteFeedUrl,
  applyFilters,
  buildDateBody,
  calendarItemLink,
  calendarRangeKeys,
  dateErrorKey,
  dateKinds,
  dateToForm,
  daysBetween,
  defaultDateForm,
  defaultFilters,
  googleSubscribeUrl,
  groupItemsByDay,
  hasActiveCalendarFilters,
  isRealDateKey,
  itemDayKeys,
  mapDateServerFields,
  nextOccurrence,
  normalizeCalendar,
  normalizeDates,
  outlookSubscribeUrl,
  remindOptions,
  validateDateForm,
  webcalUrl,
} from '../../app/utils/calendar'
import type { CalendarItem, ImportantDate } from '../../app/utils/calendar'

function item(partial: Partial<CalendarItem>): CalendarItem {
  return {
    type: 'important_date',
    id: 'x',
    spaceId: 's1',
    title: 'Title',
    start: '2026-07-20',
    end: null,
    allDay: true,
    timeZone: null,
    myRsvp: null,
    turning: null,
    kind: null,
    userId: null,
    ...partial,
  }
}

describe('items on days', () => {
  it('places date-only items on their own day', () => {
    expect(itemDayKeys(item({ type: 'birthday', start: '2026-07-20' }))).toEqual(['2026-07-20'])
  })

  it('places events on the day in their own time zone and spreads multi-day events', () => {
    expect(itemDayKeys(item({ type: 'event', start: '2026-07-17T22:30:00Z', timeZone: 'Europe/Brussels', allDay: false }))).toEqual(['2026-07-18'])
    expect(itemDayKeys(item({ type: 'event', start: '2026-07-17T10:00:00Z', end: '2026-07-19T10:00:00Z', timeZone: 'Europe/Brussels', allDay: false }))).toEqual(['2026-07-17', '2026-07-18', '2026-07-19'])
  })

  it('groups by day with dates before events and events by time', () => {
    const grouped = groupItemsByDay([
      item({ type: 'event', id: 'late', title: 'Late', start: '2026-07-20T20:00:00Z', timeZone: 'UTC', allDay: false }),
      item({ type: 'event', id: 'early', title: 'Early', start: '2026-07-20T08:00:00Z', timeZone: 'UTC', allDay: false }),
      item({ type: 'birthday', id: 'b', title: 'Birthday', start: '2026-07-20' }),
    ])
    expect(grouped.get('2026-07-20')!.map((entry) => entry.id)).toEqual(['b', 'early', 'late'])
  })
})

describe('filters', () => {
  const items = [
    item({ type: 'event', id: 'e', spaceId: 's1' }),
    item({ type: 'birthday', id: 'b', spaceId: 's2' }),
    item({ type: 'important_date', id: 'd', spaceId: 's1' }),
  ]

  it('starts with everything visible', () => {
    const filters = defaultFilters()
    expect(hasActiveCalendarFilters(filters)).toBe(false)
    expect(applyFilters(items, filters)).toHaveLength(3)
  })

  it('filters by type and space', () => {
    const filters = defaultFilters()
    filters.types.birthday = false
    expect(hasActiveCalendarFilters(filters)).toBe(true)
    expect(applyFilters(items, filters).map((entry) => entry.id)).toEqual(['e', 'd'])
    filters.spaceId = 's2'
    expect(applyFilters(items, filters)).toEqual([])
  })
})

describe('links and ranges', () => {
  it('links items to their pages', () => {
    expect(calendarItemLink({ type: 'event', id: 'e 1', spaceId: 's1' })).toBe('/spaces/s1/events/e%201')
    expect(calendarItemLink({ type: 'birthday', id: 'b', spaceId: 's1' })).toBe('/spaces/s1/members')
    expect(calendarItemLink({ type: 'important_date', id: 'd', spaceId: 's1' })).toBe('/spaces/s1/dates')
  })

  it('pads a grid range by one day on both sides and stays inside 93 days', () => {
    const range = calendarRangeKeys('2026-07-27', '2026-09-06')
    expect(range).toEqual({ from: '2026-07-26', to: '2026-09-07' })
    expect(daysBetween(range.from, range.to)).toBeLessThanOrEqual(93)
  })

  it('accepts both a wrapped and a bare list from the API', () => {
    expect(normalizeCalendar({ items: [item({})] })).toHaveLength(1)
    expect(normalizeCalendar([item({})])).toHaveLength(1)
    expect(normalizeCalendar(null)).toEqual([])
    expect(normalizeDates({ items: [] })).toEqual([])
    expect(normalizeDates(undefined)).toEqual([])
  })
})

describe('next occurrence', () => {
  it('keeps this year when it is still ahead, including today', () => {
    expect(nextOccurrence('1990-07-20', '2026-07-15')).toBe('2026-07-20')
    expect(nextOccurrence('1990-07-15', '2026-07-15')).toBe('2026-07-15')
  })

  it('rolls over to next year', () => {
    expect(nextOccurrence('1990-07-14', '2026-07-15')).toBe('2027-07-14')
  })

  it('moves 29 February to 28 February in common years', () => {
    expect(nextOccurrence('2020-02-29', '2026-07-15')).toBe('2027-02-28')
    expect(nextOccurrence('2020-02-29', '2027-07-15')).toBe('2028-02-29')
    expect(nextOccurrence('2020-02-29', '2026-01-01')).toBe('2026-02-28')
  })
})

describe('important date form', () => {
  it('defaults to a yearly reminder one day before, and an anniversary for couples', () => {
    expect(defaultDateForm('Friends')).toMatchObject({ kind: 'Custom', repeatsYearly: true, remindDaysBefore: 1 })
    expect(defaultDateForm('Couple').kind).toBe('Anniversary')
  })

  it('validates title, date and notes', () => {
    const ok = { ...defaultDateForm(), title: 'Trip', date: '2026-09-03' }
    expect(validateDateForm(ok)).toEqual({})
    expect(validateDateForm({ ...ok, title: '   ' })).toEqual({ title: 'required' })
    expect(validateDateForm({ ...ok, title: 'x'.repeat(81) })).toEqual({ title: 'tooLong' })
    expect(validateDateForm({ ...ok, title: 'x'.repeat(80) })).toEqual({})
    expect(validateDateForm({ ...ok, date: '' })).toEqual({ date: 'required' })
    expect(validateDateForm({ ...ok, date: '2026-02-30' })).toEqual({ date: 'invalid' })
    expect(validateDateForm({ ...ok, notes: 'n'.repeat(301) })).toEqual({ notes: 'tooLong' })
  })

  it('recognises real calendar dates only', () => {
    expect(isRealDateKey('2024-02-29')).toBe(true)
    expect(isRealDateKey('2026-02-29')).toBe(false)
    expect(isRealDateKey('2026-7-1')).toBe(false)
  })

  it('builds a trimmed body with null for empty notes', () => {
    expect(buildDateBody({ ...defaultDateForm(), title: ' Trip ', date: '2026-09-03', notes: '  ' })).toEqual({
      title: 'Trip',
      date: '2026-09-03',
      kind: 'Custom',
      repeatsYearly: true,
      remindDaysBefore: 1,
      notes: null,
    })
  })

  it('round-trips an existing date through the form', () => {
    const existing: ImportantDate = {
      id: 'd', spaceId: 's1', title: 'T', date: '2020-02-29', kind: 'Milestone', repeatsYearly: false, remindDaysBefore: 7, notes: null,
      createdBy: { userId: 'u', displayName: 'U', hasAvatar: false, isFormerMember: false }, createdAt: '2026-01-01T00:00:00Z', canManage: true,
    }
    expect(buildDateBody(dateToForm(existing))).toMatchObject({ title: 'T', kind: 'Milestone', repeatsYearly: false, remindDaysBefore: 7, notes: null })
  })

  it('maps server field names and statuses', () => {
    expect(mapDateServerFields({ title: 'Bad', unknown: 'x', remindDaysBefore: 'Bad too' })).toEqual({ title: 'Bad', remindDaysBefore: 'Bad too' })
    expect(dateErrorKey(403)).toBe('forbidden')
    expect(dateErrorKey(404)).toBe('notFound')
    expect(dateErrorKey(500)).toBe('generic')
  })
})

describe('calendar feed links', () => {
  it('builds a webcal link and keeps absolute urls', () => {
    expect(webcalUrl('https://framily.test/api/calendar/feed/t.ics')).toBe('webcal://framily.test/api/calendar/feed/t.ics')
    expect(absoluteFeedUrl('https://framily.test/a.ics', 'https://other.test')).toBe('https://framily.test/a.ics')
    expect(absoluteFeedUrl('/api/calendar/feed/t.ics', 'https://web.test/')).toBe('https://web.test/api/calendar/feed/t.ics')
  })

  it('builds subscribe links that encode the feed url', () => {
    expect(googleSubscribeUrl('https://f.test/a.ics?x=1')).toBe('https://calendar.google.com/calendar/r?cid=webcal%3A%2F%2Ff.test%2Fa.ics%3Fx%3D1')
    expect(outlookSubscribeUrl('https://f.test/a.ics')).toContain('url=https%3A%2F%2Ff.test%2Fa.ics')
  })
})

describe('calendar translations', () => {
  const lookup = (messages: Record<string, unknown>, path: string) => path.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown>)?.[part], messages)

  it('has every key used by the date form in both languages', () => {
    const keys = [
      ...dateKinds.map((kind) => `calendar.kinds.${kind}`),
      ...dateKinds.map((kind) => `calendar.dates.coupleKinds.${kind}`),
      ...remindOptions.map((days) => `calendar.dates.remind.${days}`),
      ...(['title', 'date', 'kind', 'remindDaysBefore', 'notes'] as const).flatMap((field) => (['required', 'tooLong', 'invalid'] as const).map((issue) => `calendar.dates.errors.${field}.${issue}`)),
      'calendar.dates.errors.forbidden',
      'calendar.dates.errors.notFound',
      'calendar.dates.errors.generic',
      'calendar.types.event',
      'calendar.types.birthday',
      'calendar.types.important_date',
    ]
    for (const key of keys) {
      expect(typeof lookup(en, key), `en ${key}`).toBe('string')
      expect(typeof lookup(nl, key), `nl ${key}`).toBe('string')
    }
  })
})
