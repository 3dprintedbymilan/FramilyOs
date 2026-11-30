import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import { navItems, primaryMobileKeys, sectionByKey } from '../../app/utils/navigation'

describe('navigation', () => {
  it('contains every section from the product specification', () => {
    const keys = navItems.map((item) => item.key)
    expect(keys).toEqual([
      'home', 'spaces', 'feed', 'events', 'memories', 'calendar', 'expenses',
      'polls', 'lists', 'quotes', 'trips', 'games', 'wrapped', 'profile',
    ])
  })

  it('keeps the mobile primary items inside the navigation', () => {
    for (const key of primaryMobileKeys) {
      expect(sectionByKey(key)).toBeDefined()
    }
  })

  it('has unique paths', () => {
    expect(new Set(navItems.map((item) => item.path)).size).toBe(navItems.length)
  })
})

describe('translations', () => {
  function flatten(value: Record<string, unknown>, prefix = ''): string[] {
    return Object.entries(value).flatMap(([key, child]) =>
      typeof child === 'object' && child !== null
        ? flatten(child as Record<string, unknown>, `${prefix}${key}.`)
        : [`${prefix}${key}`])
  }

  it('has the same keys in English and Dutch', () => {
    expect(flatten(nl).sort()).toEqual(flatten(en).sort())
  })

  it('translates every navigation item', () => {
    for (const item of navItems) {
      expect((en.nav as Record<string, string>)[item.key]).toBeTruthy()
      expect((nl.nav as Record<string, string>)[item.key]).toBeTruthy()
    }
  })
})
