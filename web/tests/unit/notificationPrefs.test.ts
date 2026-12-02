import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  clonePreferences,
  defaultPreferences,
  isLocked,
  normalizePreferences,
  prefCategories,
  prefChannels,
  samePreferences,
  timeZoneOptions,
  toggleMuted,
  toPreferencesBody,
  validateQuietHours,
} from '../../app/utils/notificationPrefs'
import { derivePushState, deviceLabel, normalizeDevices, pushSupported, urlBase64ToUint8Array } from '../../app/utils/push'
import { parsePushPayload, sameOriginPath } from '../../app/utils/pushPayload'

function keys(value: unknown, prefix = ''): string[] {
  if (!value || typeof value !== 'object') return [prefix]
  return Object.entries(value).flatMap(([key, child]) => keys(child, prefix ? `${prefix}.${key}` : key))
}

describe('notification preferences', () => {
  it('fills defaults for a missing or partial response', () => {
    const prefs = normalizePreferences(null, 'Europe/Brussels')
    expect(Object.keys(prefs.categories)).toEqual([...prefCategories])
    expect(prefs.categories.events).toEqual({ inApp: true, email: true, push: false })
    expect(prefs.quietHours).toEqual({ enabled: false, start: '22:00', end: '07:00', timeZone: 'Europe/Brussels' })
    expect(prefs.pushAvailable).toBe(false)
    const partial = normalizePreferences({ categories: { money: { inApp: true, email: false, push: true } } as never, mutedSpaceIds: ['s1'], pushAvailable: true })
    expect(partial.categories.money).toEqual({ inApp: true, email: false, push: true })
    expect(partial.categories.polls.email).toBe(true)
    expect(partial.mutedSpaceIds).toEqual(['s1'])
    expect(partial.pushAvailable).toBe(true)
  })

  it('never lets the system in-app channel be off', () => {
    const prefs = normalizePreferences({ categories: { system: { inApp: false, email: false, push: false } } as never })
    expect(prefs.categories.system.inApp).toBe(true)
    expect(isLocked('system', 'inApp')).toBe(true)
    expect(isLocked('system', 'email')).toBe(false)
    expect(isLocked('events', 'inApp')).toBe(false)
  })

  it('builds the PUT body without the read-only flag', () => {
    const body = toPreferencesBody(defaultPreferences('UTC'))
    expect(Object.keys(body).sort()).toEqual(['categories', 'mutedSpaceIds', 'quietHours'])
  })

  it('detects changes regardless of muted order', () => {
    const a = defaultPreferences('UTC')
    a.mutedSpaceIds = ['a', 'b']
    const b = clonePreferences(a)
    b.mutedSpaceIds = ['b', 'a']
    expect(samePreferences(a, b)).toBe(true)
    b.categories.polls.push = true
    expect(samePreferences(a, b)).toBe(false)
  })

  it('toggles muted spaces without duplicates', () => {
    expect(toggleMuted(['a'], 'b', true)).toEqual(['a', 'b'])
    expect(toggleMuted(['a', 'b'], 'b', true)).toEqual(['a', 'b'])
    expect(toggleMuted(['a', 'b'], 'a', false)).toEqual(['b'])
  })

  it('validates quiet hours only when enabled', () => {
    const base = { enabled: false, start: 'nope', end: '', timeZone: 'Nowhere/Land' }
    expect(validateQuietHours(base)).toEqual({})
    expect(validateQuietHours({ ...base, enabled: true })).toEqual({ start: 'invalid', end: 'invalid', timeZone: 'invalid' })
    expect(validateQuietHours({ enabled: true, start: '22:00', end: '22:00', timeZone: 'UTC' })).toEqual({ end: 'same' })
    expect(validateQuietHours({ enabled: true, start: '22:00', end: '07:30', timeZone: 'Europe/Brussels' })).toEqual({})
    expect(validateQuietHours({ enabled: true, start: '24:00', end: '07:30', timeZone: 'UTC' })).toEqual({ start: 'invalid' })
  })

  it('always offers the current time zone', () => {
    expect(timeZoneOptions('Mars/Olympus')[0]).toBe('Mars/Olympus')
    expect(timeZoneOptions('UTC')).toContain('UTC')
  })

  it('has identical English and Dutch keys, covering every category and channel', () => {
    expect(keys(nl.notificationSettings).sort()).toEqual(keys(en.notificationSettings).sort())
    for (const category of prefCategories) expect(en.notificationSettings.categories).toHaveProperty(category)
    for (const channel of prefChannels) expect(en.notificationSettings.channels).toHaveProperty(channel)
  })
})

describe('push helpers', () => {
  it('derives the card state', () => {
    const base = { supported: true, available: true, permission: 'default' as NotificationPermission, subscribed: false }
    expect(derivePushState({ ...base, supported: false })).toBe('unsupported')
    expect(derivePushState({ ...base, available: false })).toBe('unavailable')
    expect(derivePushState({ ...base, permission: 'denied' })).toBe('denied')
    expect(derivePushState({ ...base, permission: 'granted', subscribed: true })).toBe('enabled')
    expect(derivePushState({ ...base, permission: 'granted' })).toBe('default')
    expect(derivePushState(base)).toBe('default')
  })

  it('needs all three browser features', () => {
    expect(pushSupported({ hasServiceWorker: true, hasPushManager: true, hasNotification: true })).toBe(true)
    expect(pushSupported({ hasServiceWorker: true, hasPushManager: false, hasNotification: true })).toBe(false)
  })

  it('decodes a url-safe base64 key', () => {
    expect(Array.from(urlBase64ToUint8Array('AQID'))).toEqual([1, 2, 3])
    expect(Array.from(urlBase64ToUint8Array('-_8'))).toEqual([251, 255])
  })

  it('labels a device from the user agent', () => {
    expect(deviceLabel('Mozilla/5.0 (Windows NT 10.0) Chrome/120 Safari/537')).toBe('Chrome on Windows')
    expect(deviceLabel('Mozilla/5.0 (iPhone; CPU iPhone OS 17) AppleWebKit Safari')).toBe('Safari on iOS')
    expect(deviceLabel('')).toBe('Browser')
  })

  it('accepts a list or an items wrapper', () => {
    const device = { id: 'd1', label: 'Chrome', createdAt: '2026-01-01T00:00:00Z', lastSuccessAt: null }
    expect(normalizeDevices([device])).toEqual([device])
    expect(normalizeDevices({ items: [device] })).toEqual([device])
    expect(normalizeDevices(null)).toEqual([])
  })
})

describe('push payload', () => {
  const origin = 'https://framily.example'

  it('only keeps same-origin targets', () => {
    expect(sameOriginPath('/events/1?x=1#a', origin)).toBe('/events/1?x=1#a')
    expect(sameOriginPath('https://framily.example/feed', origin)).toBe('/feed')
    expect(sameOriginPath('https://evil.example/phish', origin)).toBe('/')
    expect(sameOriginPath('//evil.example/phish', origin)).toBe('/')
    expect(sameOriginPath('javascript:alert(1)', origin)).toBe('/')
    expect(sameOriginPath(undefined, origin)).toBe('/')
  })

  it('parses a payload with safe fallbacks', () => {
    expect(parsePushPayload({ title: 'Hi', body: 'There', url: '/notifications', tag: 't', type: 'event.invited' }, origin)).toEqual({
      title: 'Hi', body: 'There', url: '/notifications', tag: 't', type: 'event.invited',
    })
    expect(parsePushPayload(null, origin)).toEqual({ title: 'Framily', body: '', url: '/', tag: undefined, type: undefined })
    expect(parsePushPayload({ title: 5, url: 'https://evil.example' }, origin).url).toBe('/')
  })
})
