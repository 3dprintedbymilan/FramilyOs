import { describe, expect, it } from 'vitest'
import {
  connectableProviders,
  needsReauth,
  normalizeConnections,
  overlappingBusy,
  parseCalendarReturn,
  pickSettings,
} from '../../app/utils/calendarSync'
import type { CalendarConnection } from '../../app/utils/calendarSync'

const connection = (provider: 'google' | 'microsoft', status: CalendarConnection['status'] = 'active'): CalendarConnection => ({
  id: provider,
  provider,
  accountEmail: 'sam@example.test',
  status,
  lastSyncAt: null,
  lastError: null,
  syncEvents: true,
  syncDates: false,
  showBusy: true,
})

describe('connections', () => {
  it('normalizes missing and unknown entries', () => {
    expect(normalizeConnections(null)).toEqual({ providers: [], connections: [] })
    const result = normalizeConnections({
      providers: [{ provider: 'google', available: true }, { provider: 'yahoo' as never, available: true }],
      connections: [connection('google'), { ...connection('google'), provider: 'yahoo' as never }],
    })
    expect(result.providers).toHaveLength(1)
    expect(result.connections).toHaveLength(1)
  })

  it('offers only available providers that are not connected yet, in a stable order', () => {
    const providers = [{ provider: 'microsoft' as const, available: true }, { provider: 'google' as const, available: true }]
    expect(connectableProviders({ providers, connections: [] })).toEqual(['google', 'microsoft', 'icloud', 'ics'])
    expect(connectableProviders({ providers, connections: [connection('google')] })).toEqual(['microsoft', 'icloud', 'ics'])
    expect(connectableProviders({ providers: [{ provider: 'google', available: false }], connections: [] })).toEqual(['icloud', 'ics'])
  })

  it('detects re-auth and picks only the editable settings', () => {
    expect(needsReauth(connection('google', 'needs_reauth'))).toBe(true)
    expect(needsReauth(connection('google', 'error'))).toBe(false)
    expect(pickSettings(connection('google'))).toEqual({ syncEvents: true, syncDates: false, showBusy: true, targetCalendarId: null, importCalendarIds: [], importEvents: false })
  })

  it('parses the return query', () => {
    expect(parseCalendarReturn('connected')).toBe('connected')
    expect(parseCalendarReturn(['error', 'x'])).toBe('error')
    expect(parseCalendarReturn('other')).toBeNull()
    expect(parseCalendarReturn(undefined)).toBeNull()
  })
})

describe('overlappingBusy', () => {
  const busy = [{ start: '2026-07-17T15:00:00Z', end: '2026-07-17T17:00:00Z' }]
  const ms = (value: string) => Date.parse(value)

  it('finds overlaps and treats edges as free', () => {
    expect(overlappingBusy(busy, ms('2026-07-17T16:00:00Z'), ms('2026-07-17T18:00:00Z'))).toHaveLength(1)
    expect(overlappingBusy(busy, ms('2026-07-17T17:00:00Z'), ms('2026-07-17T18:00:00Z'))).toHaveLength(0)
    expect(overlappingBusy(busy, ms('2026-07-17T13:00:00Z'), ms('2026-07-17T15:00:00Z'))).toHaveLength(0)
  })

  it('treats an event without an end as a point and ignores bad data', () => {
    expect(overlappingBusy(busy, ms('2026-07-17T16:00:00Z'), null)).toHaveLength(1)
    expect(overlappingBusy(busy, ms('2026-07-17T18:00:00Z'), null)).toHaveLength(0)
    expect(overlappingBusy(busy, Number.NaN, null)).toEqual([])
    expect(overlappingBusy([{ start: 'x', end: 'y' }], ms('2026-07-17T16:00:00Z'), null)).toEqual([])
  })
})
