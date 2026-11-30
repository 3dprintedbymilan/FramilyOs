import { describe, expect, it } from 'vitest'
import {
  addDays,
  buildEventBody,
  buildMonthGrid,
  defaultEventForm,
  eventDayKeys,
  eventToBody,
  eventToForm,
  formatEventWhen,
  groupAttendees,
  groupEventsByDay,
  gridRange,
  isFull,
  mapServerFields,
  moveDay,
  shiftMonth,
  timeZoneOptions,
  utcToZonedWall,
  validateEventForm,
  zonedWallToUtc,
} from '../../app/utils/events'
import type { Attendee, EventFormState, EventItem } from '../../app/utils/events'

const brussels = 'Europe/Brussels'

function form(overrides: Partial<EventFormState> = {}): EventFormState {
  return {
    title: 'Barbecue',
    description: '',
    allDay: false,
    start: '2026-07-04T18:00',
    end: '2026-07-04T22:00',
    timeZone: brussels,
    location: '',
    capacity: '',
    ...overrides,
  }
}

function event(overrides: Partial<EventItem> = {}): EventItem {
  return {
    id: 'e1',
    spaceId: 's1',
    title: 'Barbecue',
    description: null,
    startsAt: '2026-07-04T16:00:00.000Z',
    endsAt: null,
    timeZone: brussels,
    allDay: false,
    location: null,
    coverImageUrl: null,
    coverImageKey: null,
    capacity: null,
    rsvpClosed: false,
    createdBy: { userId: 'u1', displayName: 'Alex', hasAvatar: false },
    createdAt: '2026-06-01T00:00:00Z',
    updatedAt: null,
    goingCount: 0,
    maybeCount: 0,
    declinedCount: 0,
    myRsvp: null,
    canManage: false,
    ...overrides,
  }
}

describe('zonedWallToUtc', () => {
  it('converts summer and winter wall times with the right offset', () => {
    expect(zonedWallToUtc('2026-07-04T18:00', brussels)).toBe('2026-07-04T16:00:00.000Z')
    expect(zonedWallToUtc('2026-01-10T18:00', brussels)).toBe('2026-01-10T17:00:00.000Z')
    expect(zonedWallToUtc('2026-07-04T18:00', 'America/New_York')).toBe('2026-07-04T22:00:00.000Z')
    expect(zonedWallToUtc('2026-07-04T18:00', 'UTC')).toBe('2026-07-04T18:00:00.000Z')
    expect(zonedWallToUtc('2026-07-04T18:00', 'Asia/Kolkata')).toBe('2026-07-04T12:30:00.000Z')
  })

  it('shifts a wall time that does not exist (spring forward) past the gap', () => {
    // 2026-03-29 02:30 never happened in Brussels: clocks jump from 02:00 to 03:00.
    expect(zonedWallToUtc('2026-03-29T02:30', brussels)).toBe('2026-03-29T01:30:00.000Z')
    expect(utcToZonedWall('2026-03-29T01:30:00.000Z', brussels)).toBe('2026-03-29T03:30')
    expect(zonedWallToUtc('2026-03-08T02:30', 'America/New_York')).toBe('2026-03-08T07:30:00.000Z')
  })

  it('uses the first occurrence of an ambiguous wall time (fall back)', () => {
    // 2026-10-25 02:30 happens twice in Brussels; the first one is still summer time (UTC+2).
    expect(zonedWallToUtc('2026-10-25T02:30', brussels)).toBe('2026-10-25T00:30:00.000Z')
    expect(zonedWallToUtc('2026-10-25T03:30', brussels)).toBe('2026-10-25T02:30:00.000Z')
    expect(zonedWallToUtc('2026-11-01T01:30', 'America/New_York')).toBe('2026-11-01T05:30:00.000Z')
  })

  it('is exact on both sides of the transitions', () => {
    expect(zonedWallToUtc('2026-03-29T01:59', brussels)).toBe('2026-03-29T00:59:00.000Z')
    expect(zonedWallToUtc('2026-03-29T03:00', brussels)).toBe('2026-03-29T01:00:00.000Z')
    expect(zonedWallToUtc('2026-10-24T23:59', brussels)).toBe('2026-10-24T21:59:00.000Z')
  })

  it('handles zones with unusual transitions', () => {
    expect(zonedWallToUtc('2026-10-04T02:30', 'Australia/Sydney')).toBe('2026-10-03T16:30:00.000Z')
    expect(zonedWallToUtc('2026-10-04T03:30', 'Australia/Sydney')).toBe('2026-10-03T16:30:00.000Z')
    expect(zonedWallToUtc('2026-04-05T02:30', 'Australia/Lord_Howe')).not.toBeNull()
  })

  it('rejects malformed or impossible wall times', () => {
    expect(zonedWallToUtc('', brussels)).toBeNull()
    expect(zonedWallToUtc('2026-02-30T10:00', brussels)).toBeNull()
    expect(zonedWallToUtc('2026-13-01T10:00', brussels)).toBeNull()
    expect(zonedWallToUtc('2026-07-04', brussels)).toBeNull()
  })

  it('round-trips with utcToZonedWall outside transitions', () => {
    for (const wall of ['2026-01-01T00:00', '2026-06-15T12:45', '2026-12-31T23:59']) {
      for (const zone of [brussels, 'America/Los_Angeles', 'Asia/Tokyo', 'UTC']) {
        expect(utcToZonedWall(zonedWallToUtc(wall, zone)!, zone)).toBe(wall)
      }
    }
  })
})

describe('event form helpers', () => {
  it('builds a timed body in the chosen zone', () => {
    const body = buildEventBody(form({ description: '  Bring food ', location: ' Garden ', capacity: '12' }), 'cover-key')
    expect(body).toEqual({
      title: 'Barbecue',
      description: 'Bring food',
      startsAt: '2026-07-04T16:00:00.000Z',
      endsAt: '2026-07-04T20:00:00.000Z',
      timeZone: brussels,
      allDay: false,
      location: 'Garden',
      capacity: 12,
      coverImageKey: 'cover-key',
    })
  })

  it('sends null for empty optional fields and omits rsvpClosed on create', () => {
    const body = buildEventBody(form({ end: '' }), null)
    expect(body.endsAt).toBeNull()
    expect(body.description).toBeNull()
    expect(body.location).toBeNull()
    expect(body.capacity).toBeNull()
    expect('rsvpClosed' in body).toBe(false)
    expect(buildEventBody(form(), null, { rsvpClosed: true }).rsvpClosed).toBe(true)
  })

  it('uses exclusive day boundaries for all-day events', () => {
    const body = buildEventBody(form({ allDay: true, start: '2026-07-04T00:00', end: '2026-07-05T00:00' }), null)
    expect(body.startsAt).toBe('2026-07-03T22:00:00.000Z')
    expect(body.endsAt).toBe('2026-07-05T22:00:00.000Z')
    expect(buildEventBody(form({ allDay: true, start: '2026-07-04T09:00', end: '' }), null).endsAt).toBeNull()
  })

  it('keeps all-day events at local midnight across a DST change', () => {
    const body = buildEventBody(form({ allDay: true, start: '2026-03-28T00:00', end: '2026-03-29T00:00' }), null)
    expect(body.startsAt).toBe('2026-03-27T23:00:00.000Z')
    expect(body.endsAt).toBe('2026-03-29T22:00:00.000Z')
  })

  it('round-trips an event through the form', () => {
    const timed = event({ startsAt: '2026-07-04T16:00:00.000Z', endsAt: '2026-07-04T20:00:00.000Z', capacity: 8, location: 'Garden', description: 'Hi' })
    const back = buildEventBody(eventToForm(timed), null)
    expect(back.startsAt).toBe(timed.startsAt)
    expect(back.endsAt).toBe(timed.endsAt)
    expect(back.capacity).toBe(8)

    const allDay = event({ allDay: true, startsAt: '2026-07-03T22:00:00.000Z', endsAt: '2026-07-05T22:00:00.000Z' })
    const allDayForm = eventToForm(allDay)
    expect(allDayForm.start.slice(0, 10)).toBe('2026-07-04')
    expect(allDayForm.end.slice(0, 10)).toBe('2026-07-05')
    const rebuilt = buildEventBody(allDayForm, null)
    expect(rebuilt.startsAt).toBe(allDay.startsAt)
    expect(rebuilt.endsAt).toBe(allDay.endsAt)
  })

  it('validates required fields, ranges and capacity', () => {
    expect(validateEventForm(form())).toEqual({})
    expect(validateEventForm(form({ title: '   ' })).title).toBe('required')
    expect(validateEventForm(form({ title: 'x'.repeat(121) })).title).toBe('tooLong')
    expect(validateEventForm(form({ description: 'x'.repeat(2001) })).description).toBe('tooLong')
    expect(validateEventForm(form({ location: 'x'.repeat(201) })).location).toBe('tooLong')
    expect(validateEventForm(form({ start: '' })).start).toBe('required')
    expect(validateEventForm(form({ end: '2026-07-04T18:00' })).end).toBe('endBeforeStart')
    expect(validateEventForm(form({ end: '2026-07-04T17:00' })).end).toBe('endBeforeStart')
    expect(validateEventForm(form({ allDay: true, start: '2026-07-04T00:00', end: '2026-07-03T00:00' })).end).toBe('endBeforeStart')
    expect(validateEventForm(form({ allDay: true, start: '2026-07-04T00:00', end: '2026-07-04T00:00' }))).toEqual({})
    expect(validateEventForm(form({ capacity: '0' })).capacity).toBe('capacityRange')
    expect(validateEventForm(form({ capacity: '1001' })).capacity).toBe('capacityRange')
    expect(validateEventForm(form({ capacity: '2.5' })).capacity).toBe('capacityRange')
    expect(validateEventForm(form({ capacity: '1000' }))).toEqual({})
    expect(validateEventForm(form({ timeZone: 'Mars/Olympus' })).timeZone).toBe('invalid')
  })

  it('creates sensible defaults on the next full hour', () => {
    const defaults = defaultEventForm(new Date('2026-07-04T15:20:00Z'), brussels)
    expect(defaults.start).toBe('2026-07-04T18:00')
    expect(defaults.end).toBe('2026-07-04T19:00')
    expect(defaultEventForm(new Date('2026-07-04T15:00:00Z'), brussels).start).toBe('2026-07-04T18:00')
  })

  it('builds a PUT body from an event with overrides', () => {
    const body = eventToBody(event({ capacity: 5 }), { rsvpClosed: true, capacity: null })
    expect(body.rsvpClosed).toBe(true)
    expect(body.capacity).toBeNull()
    expect(body.title).toBe('Barbecue')
  })

  it('maps server field names onto form fields', () => {
    expect(mapServerFields({ startsAt: 'bad', endsAt: 'worse', title: 'x', unknown: 'y' })).toEqual({ start: 'bad', end: 'worse', title: 'x' })
  })

  it('offers a time zone list including UTC and extras', () => {
    const zones = timeZoneOptions(['Pacific/Chatham'])
    expect(zones).toContain('UTC')
    expect(zones).toContain('Pacific/Chatham')
    expect(zones).toContain(brussels)
    expect(timeZoneOptions(['Not/AZone'])).not.toContain('Not/AZone')
  })
})

describe('formatEventWhen', () => {
  it('formats in the event time zone, not the viewer zone', () => {
    const when = formatEventWhen(event({ endsAt: '2026-07-04T20:00:00.000Z' }), 'en-GB', brussels)
    expect(when.text).toContain('18:00')
    expect(when.text).toContain('22:00')
    expect(when.text).toContain('4 Jul 2026')
    expect(when.zoneLabel).toBeNull()
  })

  it('adds the zone name when the viewer is elsewhere', () => {
    const when = formatEventWhen(event(), 'en-GB', 'America/New_York')
    expect(when.text).toContain('18:00')
    expect(when.zoneLabel).toBeTruthy()
  })

  it('shows both days for overnight events and a range for all-day events', () => {
    const overnight = formatEventWhen(event({ startsAt: '2026-07-04T20:00:00.000Z', endsAt: '2026-07-05T01:00:00.000Z' }), 'en-GB', brussels)
    expect(overnight.text).toContain('4 Jul')
    expect(overnight.text).toContain('5 Jul')
    const allDay = formatEventWhen(event({ allDay: true, startsAt: '2026-07-03T22:00:00.000Z', endsAt: '2026-07-05T22:00:00.000Z' }), 'en-GB', brussels)
    expect(allDay.text).toContain('4 Jul')
    expect(allDay.text).toContain('5 Jul')
    expect(allDay.text).not.toContain('6 Jul')
    expect(allDay.text).not.toContain(':')
  })

  it('follows the locale', () => {
    expect(formatEventWhen(event(), 'nl-BE', brussels).text.toLowerCase()).toContain('jul')
  })
})

describe('month grid', () => {
  it('starts on Monday and pads with adjacent days', () => {
    const weeks = buildMonthGrid(2026, 6, '2026-07-15')
    expect(weeks).toHaveLength(5)
    expect(weeks[0]![0]!.key).toBe('2026-06-29')
    expect(weeks[0]![0]!.inMonth).toBe(false)
    expect(weeks[0]![2]!.key).toBe('2026-07-01')
    expect(weeks[0]![2]!.inMonth).toBe(true)
    expect(weeks.at(-1)!.at(-1)!.key).toBe('2026-08-02')
    expect(weeks.flat().filter((day) => day.isToday).map((day) => day.key)).toEqual(['2026-07-15'])
  })

  it('uses six rows when needed and four for a Monday-aligned February', () => {
    expect(buildMonthGrid(2026, 7, '').length).toBe(6) // August 2026 starts on a Saturday
    expect(buildMonthGrid(2027, 1, '').length).toBe(4) // February 2027 starts on a Monday and has 28 days
  })

  it('handles leap years and year boundaries', () => {
    const weeks = buildMonthGrid(2028, 1, '')
    expect(weeks.flat().some((day) => day.key === '2028-02-29' && day.inMonth)).toBe(true)
    expect(shiftMonth(2026, 11, 1)).toEqual({ year: 2027, month: 0 })
    expect(shiftMonth(2026, 0, -1)).toEqual({ year: 2025, month: 11 })
    expect(addDays('2026-12-31', 1)).toBe('2027-01-01')
  })

  it('computes a padded fetch range under 62 days', () => {
    const range = gridRange(buildMonthGrid(2026, 7, ''), 'UTC')
    expect(Date.parse(range.to) - Date.parse(range.from)).toBeLessThanOrEqual(62 * 86_400_000)
    expect(range.from < '2026-07-27T00:00:00.000Z').toBe(true)
    expect(range.to > '2026-09-06T00:00:00.000Z').toBe(true)
  })

  it('places events on the days they span in their own zone', () => {
    // 23:30 Brussels on 4 July is 21:30 UTC; late-evening UTC events can be next day elsewhere.
    expect(eventDayKeys(event({ startsAt: '2026-07-04T21:30:00.000Z' }))).toEqual(['2026-07-04'])
    expect(eventDayKeys(event({ startsAt: '2026-07-04T22:30:00.000Z' }))).toEqual(['2026-07-05'])
    expect(eventDayKeys(event({ startsAt: '2026-07-04T20:00:00.000Z', endsAt: '2026-07-06T01:00:00.000Z' }))).toEqual(['2026-07-04', '2026-07-05', '2026-07-06'])
    expect(eventDayKeys(event({ startsAt: '2026-07-04T10:00:00.000Z', endsAt: '2026-07-04T22:00:00.000Z' }))).toEqual(['2026-07-04'])
    expect(eventDayKeys(event({ startsAt: '2026-07-04T10:00:00.000Z', endsAt: '2026-07-04T22:01:00.000Z' }))).toEqual(['2026-07-04', '2026-07-05'])
    expect(eventDayKeys(event({ allDay: true, startsAt: '2026-07-03T22:00:00.000Z', endsAt: '2026-07-04T22:00:00.000Z' }))).toEqual(['2026-07-04'])
  })

  it('groups and sorts events by day', () => {
    const late = event({ id: 'late', startsAt: '2026-07-04T18:00:00.000Z' })
    const early = event({ id: 'early', startsAt: '2026-07-04T08:00:00.000Z' })
    const multi = event({ id: 'multi', startsAt: '2026-07-03T10:00:00.000Z', endsAt: '2026-07-04T12:00:00.000Z' })
    const grouped = groupEventsByDay([late, early, multi])
    expect(grouped.get('2026-07-04')!.map((item) => item.id)).toEqual(['multi', 'early', 'late'])
    expect(grouped.get('2026-07-03')!.map((item) => item.id)).toEqual(['multi'])
  })

  it('moves the active day like a calendar grid', () => {
    expect(moveDay('2026-07-15', 'left')).toBe('2026-07-14')
    expect(moveDay('2026-07-15', 'right')).toBe('2026-07-16')
    expect(moveDay('2026-07-15', 'up')).toBe('2026-07-08')
    expect(moveDay('2026-07-15', 'down')).toBe('2026-07-22')
    expect(moveDay('2026-07-15', 'home')).toBe('2026-07-13')
    expect(moveDay('2026-07-15', 'end')).toBe('2026-07-19')
    expect(moveDay('2026-07-31', 'pageDown')).toBe('2026-08-31')
    expect(moveDay('2026-03-31', 'pageUp')).toBe('2026-02-28')
    expect(moveDay('2026-12-15', 'pageDown')).toBe('2027-01-15')
  })
})

describe('attendees', () => {
  const attendee = (id: string, status: Attendee['status']): Attendee => ({ user: { userId: id, displayName: id, hasAvatar: false }, status, respondedAt: '2026-06-01T00:00:00Z' })
  const members = ['a', 'b', 'c', 'd', 'e'].map((id) => ({ userId: id, displayName: id, hasAvatar: false }))

  it('groups by status and derives no response from the member list', () => {
    const groups = groupAttendees([attendee('a', 'Going'), attendee('b', 'Maybe'), attendee('c', 'Declined')], members)
    expect(groups.Going.map((item) => item.user.userId)).toEqual(['a'])
    expect(groups.Maybe.map((item) => item.user.userId)).toEqual(['b'])
    expect(groups.Declined.map((item) => item.user.userId)).toEqual(['c'])
    expect(groups.pending.map((member) => member.userId)).toEqual(['d', 'e'])
  })

  it('leaves excluded members out of no response', () => {
    const groups = groupAttendees([], members, ['d'])
    expect(groups.pending.map((member) => member.userId)).toEqual(['a', 'b', 'c', 'e'])
  })

  it('knows when an event is full', () => {
    expect(isFull({ capacity: null, goingCount: 99 })).toBe(false)
    expect(isFull({ capacity: 3, goingCount: 2 })).toBe(false)
    expect(isFull({ capacity: 3, goingCount: 3 })).toBe(true)
    expect(isFull({ capacity: 3, goingCount: 4 })).toBe(true)
  })
})
