import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  bookingToForm, budgetProgress, buildBookingBody, emptyBookingForm, formatBookingWhen, mapBookingServerFields, maskCode, normalizeBudget, normalizePacking, shareOfMax, validateBookingForm,
  buildItineraryBody, buildTripBody, defaultTripForm, emptyItineraryForm, formatDateRange, isParticipant, mergeDays, normalizeTime, sortDayItems,
  splitTrips, tripCountdown, tripDayKeys, tripErrorKey, tripLength, validateItineraryForm, validateTripForm,
} from '../../app/utils/trips'
import type { ItineraryItem, Trip } from '../../app/utils/trips'
import { calendarItemLink, dateSpanKeys, defaultFilters, groupItemsByDay, itemDayKeys, calendarIconPaths, calendarItemTypes } from '../../app/utils/calendar'
import type { CalendarItem } from '../../app/utils/calendar'
import { describeNotification, knownNotificationTypes, notificationIcon, notificationIconPaths, notificationTarget } from '../../app/utils/notifications'
import { prefCategories } from '../../app/utils/notificationPrefs'

const author = { userId: 'u1', displayName: 'Alex', hasAvatar: false, isFormerMember: false }

function trip(extra: Partial<Trip> = {}): Trip {
  return {
    id: 't1', spaceId: 's1', name: 'Rome', destination: null, startDate: '2026-08-01', endDate: '2026-08-03', description: null, coverMediaItemId: null,
    status: 'Planning', budgetCents: null, currency: 'EUR', participants: [author], createdBy: author, createdAt: '2026-07-01T10:00:00Z', updatedAt: '2026-07-01T10:00:00Z',
    canManage: true, counts: { itineraryItems: 0, bookings: 0, packingItems: 0, packedItems: 0 }, spentCents: 0, ...extra,
  }
}

function item(id: string, extra: Partial<ItineraryItem> = {}): ItineraryItem {
  return { id, tripId: 't1', day: '2026-08-01', startTime: null, endTime: null, title: id, location: null, notes: null, url: null, kind: 'Activity', position: 0, createdBy: author, createdAt: '', ...extra }
}

describe('trip dates', () => {
  it('lists every day of a range and refuses bad or oversized ranges', () => {
    expect(tripDayKeys('2026-08-30', '2026-09-02')).toEqual(['2026-08-30', '2026-08-31', '2026-09-01', '2026-09-02'])
    expect(tripDayKeys('2026-08-01', '2026-08-01')).toEqual(['2026-08-01'])
    expect(tripDayKeys(null, '2026-08-01')).toEqual([])
    expect(tripDayKeys('2026-08-05', '2026-08-01')).toEqual([])
    expect(tripDayKeys('2026-01-01', '2026-06-01')).toEqual([])
    expect(tripLength(trip())).toBe(3)
    expect(tripLength(trip({ startDate: null, endDate: null }))).toBe(0)
  })

  it('formats a date range for the locale', () => {
    expect(formatDateRange('2026-08-01', '2026-08-03', 'en-GB')).toMatch(/1.*3 Aug 2026/)
    expect(formatDateRange('2026-08-01', '2026-08-01', 'en-GB')).toBe('1 Aug 2026')
    expect(formatDateRange('2026-08-01', null, 'nl-NL')).toMatch(/1 aug/)
    expect(formatDateRange(null, null, 'en-GB')).toBe('')
  })

  it('counts down to a trip, through its days, and past it', () => {
    const base = { startDate: '2026-08-01', endDate: '2026-08-03', status: 'Planning' as const }
    expect(tripCountdown(base, '2026-07-15')).toEqual({ kind: 'until', days: 17 })
    expect(tripCountdown(base, '2026-07-31')).toEqual({ kind: 'until', days: 1 })
    expect(tripCountdown(base, '2026-08-01')).toEqual({ kind: 'ongoing', day: 1, total: 3 })
    expect(tripCountdown(base, '2026-08-03')).toEqual({ kind: 'ongoing', day: 3, total: 3 })
    expect(tripCountdown(base, '2026-08-05')).toEqual({ kind: 'ended', days: 2 })
    expect(tripCountdown({ ...base, startDate: null, endDate: null }, '2026-08-05')).toEqual({ kind: 'none' })
  })

  it('splits trips into upcoming (soonest first) and past (latest first)', () => {
    const list = [
      trip({ id: 'late', startDate: '2026-12-01', createdAt: '1' }),
      trip({ id: 'soon', startDate: '2026-08-01', createdAt: '2' }),
      trip({ id: 'undated', startDate: null, endDate: null, createdAt: '3' }),
      trip({ id: 'done-old', status: 'Done', startDate: '2026-01-01', createdAt: '4' }),
      trip({ id: 'cancelled', status: 'Cancelled', startDate: '2026-06-01', createdAt: '5' }),
    ]
    const { upcoming, past } = splitTrips(list)
    expect(upcoming.map((entry) => entry.id)).toEqual(['soon', 'late', 'undated'])
    expect(past.map((entry) => entry.id)).toEqual(['cancelled', 'done-old'])
  })

  it('knows participants', () => {
    expect(isParticipant(trip(), 'u1')).toBe(true)
    expect(isParticipant(trip(), 'u2')).toBe(false)
    expect(isParticipant(trip(), null)).toBe(false)
  })
})

describe('trip form', () => {
  const form = (extra = {}) => ({ ...defaultTripForm(), name: 'Rome', ...extra })

  it('validates names, dates and budget', () => {
    expect(validateTripForm(form(), 'en')).toEqual({})
    expect(validateTripForm(form({ name: '  ' }), 'en').name).toBe('trips.form.validation.nameRequired')
    expect(validateTripForm(form({ name: 'x'.repeat(81) }), 'en').name).toBe('trips.form.validation.nameTooLong')
    expect(validateTripForm(form({ startDate: '2026-08-05', endDate: '2026-08-01' }), 'en').endDate).toBe('trips.form.validation.endBeforeStart')
    expect(validateTripForm(form({ startDate: '2026-01-01', endDate: '2026-04-01' }), 'en').endDate).toBe('trips.form.validation.tooLong')
    expect(validateTripForm(form({ endDate: '2026-08-05' }), 'en').startDate).toBe('trips.form.validation.startRequired')
    expect(validateTripForm(form({ startDate: '2026-02-31' }), 'en').startDate).toBe('trips.form.validation.dateInvalid')
    expect(validateTripForm(form({ budget: 'abc' }), 'en').budget).toBe('trips.form.validation.budgetInvalid')
    expect(validateTripForm(form({ currency: 'XXX' }), 'en').currency).toBe('trips.form.validation.currencyInvalid')
  })

  it('builds the request body: a start date alone is a one day trip, the budget is in cents', () => {
    const body = buildTripBody(form({ startDate: '2026-08-01', budget: '1.250,50', destination: ' Rome ' }), 'nl-NL', false)
    expect(body).toEqual({ name: 'Rome', destination: 'Rome', startDate: '2026-08-01', endDate: '2026-08-01', description: null, budgetCents: 125050, currency: 'EUR' })
    expect(buildTripBody(form(), 'en', true)).toMatchObject({ startDate: null, endDate: null, budgetCents: null, status: 'Planning' })
  })
})

describe('itinerary', () => {
  it('accepts H:mm and HH:mm times', () => {
    expect(normalizeTime('9:05')).toBe('09:05')
    expect(normalizeTime('21:30')).toBe('21:30')
    expect(normalizeTime('24:00')).toBeNull()
    expect(normalizeTime('9:5')).toBeNull()
  })

  it('validates items against the trip dates and times', () => {
    const range = { startDate: '2026-08-01', endDate: '2026-08-03' }
    const form = (extra = {}) => ({ ...emptyItineraryForm('2026-08-02'), title: 'Museum', ...extra })
    expect(validateItineraryForm(form(), range)).toEqual({})
    expect(validateItineraryForm(form({ title: '' }), range).title).toBe('trips.itinerary.validation.titleRequired')
    expect(validateItineraryForm(form({ day: '2026-09-01' }), range).day).toBe('trips.itinerary.validation.dayOutside')
    expect(validateItineraryForm(form({ day: '2026-09-01' }), null)).toEqual({})
    expect(validateItineraryForm(form({ startTime: '25:00' }), range).startTime).toBe('trips.itinerary.validation.timeInvalid')
    expect(validateItineraryForm(form({ endTime: '10:00' }), range).endTime).toBe('trips.itinerary.validation.endNeedsStart')
    expect(validateItineraryForm(form({ startTime: '10:00', endTime: '09:00' }), range).endTime).toBe('trips.itinerary.validation.endBeforeStart')
    expect(validateItineraryForm(form({ url: 'http://x.test' }), range).url).toBe('trips.itinerary.validation.urlInvalid')
  })

  it('builds a body with canonical times and nulls for empty fields', () => {
    expect(buildItineraryBody({ ...emptyItineraryForm('2026-08-02', 'Food'), title: ' Lunch ', startTime: '9:30' })).toEqual({
      day: '2026-08-02', startTime: '09:30', endTime: null, title: 'Lunch', location: null, notes: null, url: null, kind: 'Food',
    })
  })

  it('orders items by time (untimed last) then position, and merges empty trip days in', () => {
    const items = [item('c', { position: 2 }), item('b', { startTime: '12:00', position: 1 }), item('a', { startTime: '09:00', position: 3 }), item('d', { position: 0 })]
    expect(sortDayItems(items).map((entry) => entry.id)).toEqual(['a', 'b', 'd', 'c'])
    const days = mergeDays(['2026-08-01', '2026-08-02'], [{ day: '2026-08-02', items: [item('x', { day: '2026-08-02' })] }, { day: '2026-07-31', items: [item('y', { day: '2026-07-31' })] }])
    expect(days.map((entry) => [entry.day, entry.items.length])).toEqual([['2026-07-31', 1], ['2026-08-01', 0], ['2026-08-02', 1]])
  })
})

describe('bookings', () => {
  const form = (extra = {}) => ({ ...emptyBookingForm(), title: 'Hotel', ...extra })

  it('validates title, code, link, dates and cost', () => {
    expect(validateBookingForm(form(), 'en', 'Europe/Brussels')).toEqual({})
    expect(validateBookingForm(form({ title: '' }), 'en').title).toBe('trips.bookings.validation.titleRequired')
    expect(validateBookingForm(form({ confirmationCode: 'x'.repeat(41) }), 'en').confirmationCode).toBe('trips.bookings.validation.codeTooLong')
    expect(validateBookingForm(form({ url: 'http://x.test' }), 'en').url).toBe('trips.bookings.validation.urlInvalid')
    expect(validateBookingForm(form({ cost: 'abc' }), 'en').cost).toBe('trips.bookings.validation.costInvalid')
    expect(validateBookingForm(form({ startsAt: '2026-08-02T10:00', endsAt: '2026-08-02T09:00' }), 'en', 'Europe/Brussels').endsAt).toBe('trips.bookings.validation.endBeforeStart')
    expect(validateBookingForm(form({ startsAt: 'nope' }), 'en').startsAt).toBe('trips.bookings.validation.dateInvalid')
  })

  it('converts local times to UTC and the cost to cents, and back for editing', () => {
    const body = buildBookingBody(form({ startsAt: '2026-08-02T09:00', cost: '45,50', paidByUserId: 'u1', confirmationCode: ' AB1 ' }), 'nl-NL', 'Europe/Brussels')
    expect(body).toMatchObject({ startsAt: '2026-08-02T07:00:00.000Z', endsAt: null, costCents: 4550, paidByUserId: 'u1', confirmationCode: 'AB1', currency: 'EUR', status: 'Idea' })
    const again = bookingToForm({
      id: 'b', tripId: 't', kind: 'Hotel', title: 'Hotel', provider: null, confirmationCode: 'AB1', startsAt: '2026-08-02T07:00:00.000Z', endsAt: null, location: null, url: null,
      costCents: 4550, currency: 'EUR', paidBy: author, sharedExpenseId: null, notes: null, status: 'Booked', createdBy: author, createdAt: '',
    }, 'en', 'Europe/Brussels')
    expect(again).toMatchObject({ startsAt: '2026-08-02T09:00', cost: '45.50', paidByUserId: 'u1', status: 'Booked' })
  })

  it('maps server fields and masks codes', () => {
    expect(mapBookingServerFields({ costCents: 'bad', title: 'short' })).toEqual({ cost: 'bad', title: 'short' })
    expect(maskCode('ABC123XY')).toBe('••••XY')
    expect(maskCode('A')).toBe('••••A')
  })

  it('formats when a booking happens', () => {
    expect(formatBookingWhen({ startsAt: null, endsAt: null }, 'en-GB')).toBe('')
    expect(formatBookingWhen({ startsAt: '2026-08-02T07:00:00Z', endsAt: null }, 'en-GB', 'Europe/Brussels')).toMatch(/2 Aug 2026.*09:00/)
  })
})

describe('budget', () => {
  it('computes progress, remaining and overspending', () => {
    expect(budgetProgress(42_000, 100_000)).toEqual({ percent: 42, over: false, remainingCents: 58_000, overCents: 0 })
    expect(budgetProgress(120_000, 100_000)).toEqual({ percent: 100, over: true, remainingCents: -20_000, overCents: 20_000 })
    expect(budgetProgress(500, null)).toEqual({ percent: 0, over: false, remainingCents: null, overCents: 0 })
    expect(budgetProgress(0, 0).over).toBe(false)
  })

  it('normalizes the budget response, biggest first, and scales share bars', () => {
    const budget = normalizeBudget({ budgetCents: 1000, spentCents: 400, byKind: [{ kind: 'Car', cents: 100 }, { kind: 'Hotel', cents: 300 }], byPerson: [] })
    expect(budget.byKind.map((row) => row.kind)).toEqual(['Hotel', 'Car'])
    expect(budget.remainingCents).toBe(600)
    expect(normalizeBudget(null)).toMatchObject({ budgetCents: null, spentCents: 0, remainingCents: null })
    expect(shareOfMax(300, [300, 100])).toBe(100)
    expect(shareOfMax(100, [300, 100])).toBe(33)
    expect(shareOfMax(0, [])).toBe(0)
  })
})

describe('packing', () => {
  it('accepts a plain array or a page and counts items when counts are missing', () => {
    expect(normalizePacking([{ id: 'l1', title: 'Clothes', itemCount: 3, doneCount: 1 }])).toEqual([{ id: 'l1', title: 'Clothes', itemCount: 3, doneCount: 1, tripId: null }])
    expect(normalizePacking({ items: [{ id: 'l2', title: 'Bag', items: [{ done: true }, { done: false }] }] })).toEqual([{ id: 'l2', title: 'Bag', itemCount: 2, doneCount: 1, tripId: null }])
    expect(normalizePacking(null)).toEqual([])
  })
})

describe('trip errors', () => {
  it('maps codes and statuses to messages', () => {
    expect(tripErrorKey({ status: 409, code: 'limit_reached' })).toBe('trips.errors.limitReached')
    expect(tripErrorKey({ status: 409, code: 'space_archived' })).toBe('trips.errors.spaceArchived')
    expect(tripErrorKey({ status: 403 })).toBe('trips.errors.forbidden')
    expect(tripErrorKey({ status: 404 })).toBe('trips.errors.notFound')
    expect(tripErrorKey({ status: 500 }, 'trips.errors.cancelFailed')).toBe('trips.errors.cancelFailed')
  })
})

describe('calendar', () => {
  const entry = (extra: Partial<CalendarItem>): CalendarItem => ({
    type: 'trip', id: 't1', spaceId: 's1', title: 'Rome', start: '2026-08-01', end: '2026-08-04', allDay: true, timeZone: null, myRsvp: null, turning: null, kind: null, userId: null, ...extra,
  })

  it('spans a trip over its days with an exclusive end', () => {
    expect(dateSpanKeys('2026-08-01', '2026-08-04')).toEqual(['2026-08-01', '2026-08-02', '2026-08-03'])
    expect(dateSpanKeys('2026-08-01', null)).toEqual(['2026-08-01'])
    expect(dateSpanKeys('2026-08-01', '2026-08-01')).toEqual(['2026-08-01'])
    expect(itemDayKeys(entry({}))).toEqual(['2026-08-01', '2026-08-02', '2026-08-03'])
    expect(itemDayKeys(entry({ type: 'festival', start: '2026-08-01', end: '2026-08-02' }))).toEqual(['2026-08-01'])
  })

  it('puts a timed trip item on the day it happens in the viewer zone', () => {
    const planned = entry({ type: 'trip_item', start: '2026-08-02T09:00:00Z', end: '2026-08-02T10:00:00Z', allDay: false, tripId: 't1' })
    expect(itemDayKeys(planned)).toHaveLength(1)
    const grouped = groupItemsByDay([planned, entry({})])
    expect(grouped.get('2026-08-02')?.map((value) => value.type)).toEqual(['trip', 'trip_item'])
  })

  it('links, icons and filters cover the new types', () => {
    expect(calendarItemLink({ type: 'trip', id: 't 1', spaceId: 's1' })).toBe('/spaces/s1/trips/t%201')
    expect(calendarItemLink({ type: 'trip_item', id: 'i1', spaceId: 's1', tripId: 't1' })).toBe('/spaces/s1/trips/t1?tab=itinerary')
    expect(calendarItemLink({ type: 'trip_item', id: 'i1', spaceId: 's1' })).toBe('/spaces/s1/trips')
    expect(calendarItemLink({ type: 'festival', id: 'f1', spaceId: 's1' })).toBe('/spaces/s1/festivals/f1')
    for (const type of ['trip', 'trip_item', 'festival'] as const) {
      expect(calendarItemTypes).toContain(type)
      expect(calendarIconPaths[type]).toBeTruthy()
      expect(defaultFilters().types[type]).toBe(true)
      expect((en.calendar.types as Record<string, string>)[type]).toBeTruthy()
      expect((nl.calendar.types as Record<string, string>)[type]).toBeTruthy()
    }
    expect(new Set(['trip', 'trip_item', 'festival', 'event'].map((type) => calendarIconPaths[type as keyof typeof calendarIconPaths])).size).toBe(4)
  })
})

describe('notifications and preferences', () => {
  it('describes trip notifications', () => {
    expect(describeNotification('trip.invited', { tripName: 'Rome', invitedBy: 'Alex', spaceName: 'Crew' }, 'en')).toEqual({
      key: 'notifications.messages.tripInvited', params: { name: 'Rome', invitedBy: 'Alex', spaceName: 'Crew' },
    })
    expect(describeNotification('trip.updated', { name: 'Rome' }, 'en').key).toBe('notifications.messages.tripUpdated')
    const seven = describeNotification('trip.reminder', { tripName: 'Rome', daysBefore: 7 }, 'en')
    expect(seven.key).toBe('notifications.messages.tripReminder')
    expect(seven.params.when).toBe('in 7 days')
    expect(describeNotification('trip.reminder', { tripName: 'Rome', daysBefore: 1 }, 'en').params.when).toBe('tomorrow')
    expect(describeNotification('trip.reminder', { tripName: 'Rome' }, 'en').key).toBe('notifications.messages.tripReminderSoon')
  })

  it('has icons, targets and a preference category', () => {
    for (const type of ['trip.invited', 'trip.updated', 'trip.reminder']) {
      expect(knownNotificationTypes).toContain(type)
      expect(notificationIconPaths[notificationIcon(type)]).toBeTruthy()
      expect(notificationIcon(type)).toBe('plane')
    }
    expect(notificationTarget({ spaceId: 's1', type: 'trip.invited', payload: { tripId: 't 1' } })).toBe('/spaces/s1/trips/t%201')
    expect(notificationTarget({ spaceId: 's1', type: 'trip.reminder', payload: {} })).toBe('/spaces/s1/trips')
    expect(prefCategories).toContain('trips')
  })
})

function flatten(value: unknown, prefix = ''): string[] {
  if (value === null || typeof value !== 'object') return [prefix]
  return Object.entries(value as Record<string, unknown>).flatMap(([key, child]) => flatten(child, prefix ? `${prefix}.${key}` : key))
}

describe('translations', () => {
  it('has identical keys in English and Dutch for trips, restaurants and festivals', () => {
    for (const section of ['trips', 'restaurants', 'festivals'] as const) {
      const english = (en as Record<string, unknown>)[section]
      const dutch = (nl as Record<string, unknown>)[section]
      if (english === undefined && dutch === undefined) continue
      expect(flatten(dutch).sort()).toEqual(flatten(english).sort())
    }
    expect(flatten(nl.notifications.messages).sort()).toEqual(flatten(en.notifications.messages).sort())
    expect(Object.keys(nl.notificationSettings.categories).sort()).toEqual(Object.keys(en.notificationSettings.categories).sort())
    expect(en.notificationSettings.categories).toHaveProperty('trips')
  })
})
