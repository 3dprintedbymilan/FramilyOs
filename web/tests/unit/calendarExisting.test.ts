import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import { applyFilters, calendarItemLink, defaultFilters, groupItemsByDay, hasActiveCalendarFilters, itemDayKeys } from '../../app/utils/calendar'
import type { CalendarItem } from '../../app/utils/calendar'
import {
  canWriteTo,
  chooserSettings,
  connectableProviders,
  connectionToSetUp,
  normalizeAccountCalendars,
  normalizeConnections,
  normalizeIcsUrl,
  pickSettings,
  sortCalendars,
  toggleId,
  validateIcloud,
  validateIcs,
  connectionWithDefaults,
} from '../../app/utils/calendarSync'
import type { CalendarConnection } from '../../app/utils/calendarSync'

function keys(value: unknown, prefix = ''): string[] {
  if (!value || typeof value !== 'object') return [prefix]
  return Object.entries(value).flatMap(([key, child]) => keys(child, prefix ? `${prefix}.${key}` : key))
}

const external = (partial: Partial<CalendarItem>): CalendarItem => ({
  type: 'external',
  id: 'x1',
  spaceId: '',
  connectionId: 'c1',
  calendarName: 'Personal',
  title: 'Dentist',
  start: '2026-07-17T07:00:00Z',
  end: '2026-07-17T08:00:00Z',
  allDay: false,
  timeZone: null,
  myRsvp: null,
  turning: null,
  kind: null,
  userId: null,
  ...partial,
})

const connection = (partial: Partial<CalendarConnection> = {}): CalendarConnection => ({
  id: 'c1',
  provider: 'google',
  accountEmail: 'sam@example.test',
  status: 'active',
  lastSyncAt: null,
  lastError: null,
  syncEvents: true,
  syncDates: true,
  showBusy: false,
  ...partial,
})

describe('translations', () => {
  it('keeps en and nl identical for the whole calendar section', () => {
    expect(keys(nl.calendar).sort()).toEqual(keys(en.calendar).sort())
  })

  it('has no empty strings', () => {
    for (const key of keys(en.calendar)) {
      const value = key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown>)[part], en.calendar)
      expect(value, key).not.toBe('')
    }
  })
})

describe('external calendar items', () => {
  it('places timed items on the viewer day and all-day items on their dates with an exclusive end', () => {
    expect(itemDayKeys(external({}))).toEqual(['2026-07-17'])
    expect(itemDayKeys(external({ allDay: true, start: '2026-07-20', end: '2026-07-22' }))).toEqual(['2026-07-20', '2026-07-21'])
    expect(itemDayKeys(external({ allDay: true, start: '2026-07-20', end: null }))).toEqual(['2026-07-20'])
  })

  it('sorts them with events and never links to a space page', () => {
    const grouped = groupItemsByDay([external({}), external({ id: 'x2', title: 'Aaa', start: '2026-07-17T05:00:00Z', end: null })])
    expect(grouped.get('2026-07-17')?.map((entry) => entry.id)).toEqual(['x2', 'x1'])
    expect(calendarItemLink(external({}))).toBe('/calendar')
  })

  it('filters them with the My calendars chip and hides them when a space is chosen', () => {
    const filters = defaultFilters()
    expect(filters.types.external).toBe(true)
    expect(applyFilters([external({})], filters)).toHaveLength(1)
    filters.types.external = false
    expect(hasActiveCalendarFilters(filters)).toBe(true)
    expect(applyFilters([external({})], filters)).toEqual([])
    const bySpace = { ...defaultFilters(), spaceId: 's1' }
    expect(applyFilters([external({ spaceId: 's1' })], bySpace)).toEqual([])
  })
})

describe('providers and connections', () => {
  it('always offers iCloud and calendar links unless the server says otherwise', () => {
    const none = { providers: [], connections: [] }
    expect(connectableProviders(none)).toEqual(['icloud', 'ics'])
    expect(connectableProviders({ providers: [{ provider: 'icloud', available: false }], connections: [] })).toEqual(['ics'])
    const google = { providers: [{ provider: 'google' as const, available: true }], connections: [connection()] }
    expect(connectableProviders(google)).toEqual(['icloud', 'ics'])
  })

  it('allows several calendar links but only one iCloud account', () => {
    const connected = { providers: [], connections: [connection({ id: 'a', provider: 'icloud' }), connection({ id: 'b', provider: 'ics' })] }
    expect(connectableProviders(connected)).toEqual(['ics'])
  })

  it('only writes to providers other than a calendar link', () => {
    expect(canWriteTo('icloud')).toBe(true)
    expect(canWriteTo('ics')).toBe(false)
  })

  it('fills defaults for connections from an older API', () => {
    const [normalized] = normalizeConnections({ providers: [], connections: [connection()] }).connections
    expect(normalized).toMatchObject({ targetCalendarId: null, importCalendarIds: [], importEvents: false })
    expect(connectionWithDefaults(connection({ importCalendarIds: ['a'] })).importCalendarIds).toEqual(['a'])
  })

  it('sends the full settings including the chosen calendars', () => {
    expect(pickSettings(connection({ targetCalendarId: 'work', importCalendarIds: ['a', 'b'] }))).toEqual({
      syncEvents: true,
      syncDates: true,
      showBusy: false,
      targetCalendarId: 'work',
      importCalendarIds: ['a', 'b'],
      importEvents: true,
    })
  })

  it('turns the chooser state into settings', () => {
    const base = pickSettings(connection())
    expect(chooserSettings(base, '', [])).toMatchObject({ targetCalendarId: null, importCalendarIds: [], importEvents: false })
    expect(chooserSettings(base, 'work', ['a'])).toMatchObject({ targetCalendarId: 'work', importCalendarIds: ['a'], importEvents: true })
    expect(toggleId(['a'], 'b', true)).toEqual(['a', 'b'])
    expect(toggleId(['a', 'b'], 'a', false)).toEqual(['b'])
    expect(toggleId(['a'], 'a', true)).toEqual(['a'])
  })

  it('sets up the newest unsynced connection that has calendars to choose', () => {
    expect(connectionToSetUp([connection({ lastSyncAt: '2026-07-15T08:00:00Z' })])).toBeNull()
    expect(connectionToSetUp([connection({ provider: 'ics' })])).toBeNull()
    expect(connectionToSetUp([connection({ id: 'new' })])?.id).toBe('new')
  })
})

describe('account calendars', () => {
  it('normalizes the list, drops broken rows and ignores unsafe colors', () => {
    const list = normalizeAccountCalendars([
      { id: 'b', name: 'Work', primary: false, writable: true, color: 'red; background: url(x)' },
      { id: '', name: 'Broken', primary: false, writable: true, color: null },
      { id: 'a', name: 'Main', primary: true, writable: true, color: '#1a73e8' },
    ])
    expect(list.map((entry) => entry.id)).toEqual(['b', 'a'])
    expect(list[0]!.color).toBeNull()
    expect(list[1]!.color).toBe('#1a73e8')
    expect(normalizeAccountCalendars({ items: [] })).toEqual([])
    expect(normalizeAccountCalendars(null)).toEqual([])
  })

  it('lists the primary calendar first', () => {
    const sorted = sortCalendars([
      { id: 'b', name: 'Alpha', primary: false, writable: true, color: null },
      { id: 'a', name: 'Zed', primary: true, writable: true, color: null },
    ])
    expect(sorted.map((entry) => entry.id)).toEqual(['a', 'b'])
  })
})

describe('connect forms', () => {
  it('converts webcal links and requires https', () => {
    expect(normalizeIcsUrl(' webcal://club.example/a.ics ')).toBe('https://club.example/a.ics')
    expect(validateIcs('https://club.example/a.ics', 'Club')).toEqual({})
    expect(validateIcs('webcal://club.example/a.ics', 'Club')).toEqual({})
    expect(validateIcs('http://club.example/a.ics', 'Club')).toEqual({ url: 'notHttps' })
    expect(validateIcs('', '')).toEqual({ url: 'required', name: 'required' })
    expect(validateIcs('club', 'Club')).toEqual({ url: 'invalid' })
    expect(validateIcs('https://club.example/a.ics', 'x'.repeat(81))).toEqual({ name: 'tooLong' })
  })

  it('checks the Apple ID and requires a password', () => {
    expect(validateIcloud('sam@icloud.com', 'abcd-efgh')).toEqual({})
    expect(validateIcloud('', '')).toEqual({ appleId: 'required', appPassword: 'required' })
    expect(validateIcloud('sam', 'x')).toEqual({ appleId: 'invalid' })
  })
})
