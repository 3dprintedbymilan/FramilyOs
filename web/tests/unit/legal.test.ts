import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import { legalKeys, privacySections, termsSections } from '../../app/utils/legal'
import { externalHttpUrl, isNativeApp } from '../../app/utils/nativeApp'
import { isPublicPath } from '../../app/utils/publicPaths'

function lookup(messages: Record<string, unknown>, key: string): unknown {
  return key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], messages)
}

describe('legal pages', () => {
  const keys = [...legalKeys('privacy', privacySections), ...legalKeys('terms', termsSections)]

  it('has text for every section in English and Dutch', () => {
    for (const key of keys) {
      expect(typeof lookup(en, key), `en ${key}`).toBe('string')
      expect(typeof lookup(nl, key), `nl ${key}`).toBe('string')
    }
  })

  it('has no unused section text', () => {
    const used = new Set(keys)
    const flat = (node: Record<string, unknown>, prefix: string): string[] =>
      Object.entries(node).flatMap(([key, value]) =>
        typeof value === 'object' && value !== null ? flat(value as Record<string, unknown>, `${prefix}${key}.`) : [`${prefix}${key}`])
    for (const key of [...flat(en.legal.privacy, 'legal.privacy.'), ...flat(en.legal.terms, 'legal.terms.')]) {
      expect(used.has(key), key).toBe(true)
    }
  })

  it('is reachable without signing in', () => {
    expect(isPublicPath('/privacy')).toBe(true)
    expect(isPublicPath('/terms')).toBe(true)
  })

  it('mentions in-app account deletion', () => {
    expect(en.legal.privacy.deletion.p1).toContain('Delete account')
    expect(nl.legal.privacy.deletion.p1).toContain('Account verwijderen')
  })
})

describe('native app detection', () => {
  it('recognises the shell user agent suffix', () => {
    expect(isNativeApp('Mozilla/5.0 (Linux; Android 14) Chrome/126 FramilyApp')).toBe(true)
    expect(isNativeApp('Mozilla/5.0 (Linux; Android 14) Chrome/126')).toBe(false)
    expect(isNativeApp(undefined)).toBe(false)
  })

  it('only sends other-origin http links to the system browser', () => {
    const origin = 'https://app.example.test'
    expect(externalHttpUrl('https://other.example.org/page', origin)).toBe('https://other.example.org/page')
    expect(externalHttpUrl('/spaces', origin)).toBeNull()
    expect(externalHttpUrl('https://app.example.test/events', origin)).toBeNull()
    expect(externalHttpUrl('mailto:a@example.test', origin)).toBeNull()
    expect(externalHttpUrl('tel:+3212345678', origin)).toBeNull()
    expect(externalHttpUrl(null, origin)).toBeNull()
  })
})
