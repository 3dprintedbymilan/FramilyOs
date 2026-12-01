import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  applyFavorite,
  attributionOf,
  buildQuoteBody,
  defaultQuoteForm,
  effectiveSearch,
  hasActiveFilters,
  normalizeSearch,
  otherAttribution,
  quoteErrorKey,
  quoteToForm,
  quotesQuery,
  searchStatus,
  serverFieldToQuoteField,
  validateQuoteForm,
} from '../../app/utils/quotes'
import type { Quote, QuoteAuthor } from '../../app/utils/quotes'

const member: QuoteAuthor = { userId: 'alex', displayName: 'Alex', hasAvatar: false, isFormerMember: false }
const former: QuoteAuthor = { userId: null, displayName: 'Former member', hasAvatar: false, isFormerMember: true }

function quote(extra: Partial<Quote> = {}): Quote {
  return {
    id: 'q',
    spaceId: 's',
    text: 'Hello',
    attributedToName: null,
    attributedTo: null,
    saidOn: null,
    context: null,
    favoriteCount: 0,
    favoritedByMe: false,
    createdBy: member,
    createdAt: '2026-07-01T00:00:00Z',
    updatedAt: null,
    canManage: false,
    ...extra,
  }
}

const now = new Date('2026-07-15T10:00:00Z')
const zone = 'Europe/Brussels'

describe('search', () => {
  it('normalizes whitespace', () => {
    expect(normalizeSearch('  big   duck ')).toBe('big duck')
  })

  it('needs two characters', () => {
    expect(searchStatus('')).toBe('empty')
    expect(searchStatus('   ')).toBe('empty')
    expect(searchStatus('a')).toBe('short')
    expect(searchStatus(' a ')).toBe('short')
    expect(searchStatus('ab')).toBe('ready')
    expect(searchStatus('é')).toBe('short')
    expect(searchStatus('😀😀')).toBe('ready')
  })

  it('only sends a ready term', () => {
    expect(effectiveSearch('a')).toBeNull()
    expect(effectiveSearch(' duck ')).toBe('duck')
  })

  it('builds the query string with encoding', () => {
    expect(quotesQuery({ search: '', attributedTo: '', favorites: false })).toBe('')
    expect(quotesQuery({ search: 'a', attributedTo: '', favorites: false })).toBe('')
    expect(quotesQuery({ search: '100% & more_', attributedTo: 'u1', favorites: true }, 'c1', 20)).toBe('?search=100%25+%26+more_&attributedTo=u1&favorites=true&cursor=c1&limit=20')
  })

  it('knows when filters are active', () => {
    expect(hasActiveFilters({ search: 'a', attributedTo: '', favorites: false })).toBe(false)
    expect(hasActiveFilters({ search: 'ab', attributedTo: '', favorites: false })).toBe(true)
    expect(hasActiveFilters({ search: '', attributedTo: 'u', favorites: false })).toBe(true)
    expect(hasActiveFilters({ search: '', attributedTo: '', favorites: true })).toBe(true)
  })
})

describe('attributionOf', () => {
  it('prefers the member, then the free text name', () => {
    expect(attributionOf(quote({ attributedTo: member, attributedToName: 'Ignored' }), 'Former member')).toBe('Alex')
    expect(attributionOf(quote({ attributedToName: ' Grandma ' }), 'Former member')).toBe('Grandma')
    expect(attributionOf(quote(), 'Former member')).toBeNull()
  })

  it('uses the localized label for former members', () => {
    expect(attributionOf(quote({ attributedTo: former }), 'Voormalig lid')).toBe('Voormalig lid')
    expect(attributionOf(quote({ attributedTo: { ...former, displayName: '' } }), 'Voormalig lid')).toBe('Voormalig lid')
    expect(attributionOf(quote({ attributedTo: { userId: null, displayName: 'Old Name', hasAvatar: false, isFormerMember: true } }), 'Voormalig lid')).toBe('Voormalig lid')
  })
})

describe('applyFavorite', () => {
  it('changes the flag and the count once', () => {
    const on = applyFavorite(quote({ favoriteCount: 2 }), true)
    expect(on.favoritedByMe).toBe(true)
    expect(on.favoriteCount).toBe(3)
    expect(applyFavorite(on, true)).toBe(on)
    expect(applyFavorite(on, false).favoriteCount).toBe(2)
    expect(applyFavorite(quote({ favoritedByMe: true, favoriteCount: 0 }), false).favoriteCount).toBe(0)
  })
})

describe('quote form', () => {
  const filled = (extra = {}) => ({ ...defaultQuoteForm(), text: 'Never trust a duck', ...extra })

  it('accepts text only', () => {
    expect(validateQuoteForm(filled(), now, zone)).toEqual({})
  })

  it('checks the text', () => {
    expect(validateQuoteForm(filled({ text: ' ' }), now, zone).text).toBe('quotes.form.validation.textRequired')
    expect(validateQuoteForm(filled({ text: 'x'.repeat(501) }), now, zone).text).toBe('quotes.form.validation.textTooLong')
    expect(validateQuoteForm(filled({ text: 'x'.repeat(500) }), now, zone).text).toBeUndefined()
  })

  it('needs a name only for free text attribution', () => {
    expect(validateQuoteForm(filled({ attribution: otherAttribution }), now, zone).name).toBe('quotes.form.validation.nameRequired')
    expect(validateQuoteForm(filled({ attribution: otherAttribution, name: 'x'.repeat(61) }), now, zone).name).toBe('quotes.form.validation.nameTooLong')
    expect(validateQuoteForm(filled({ attribution: otherAttribution, name: 'Bob' }), now, zone)).toEqual({})
    expect(validateQuoteForm(filled({ attribution: 'alex', name: '' }), now, zone)).toEqual({})
  })

  it('checks the date range relative to the time zone', () => {
    expect(validateQuoteForm(filled({ saidOn: '2026-07-16' }), now, zone)).toEqual({})
    expect(validateQuoteForm(filled({ saidOn: '2026-07-17' }), now, zone).saidOn).toBe('quotes.form.validation.dateFuture')
    expect(validateQuoteForm(filled({ saidOn: '1899-12-31' }), now, zone).saidOn).toBe('quotes.form.validation.dateTooOld')
    expect(validateQuoteForm(filled({ saidOn: '1900-01-01' }), now, zone)).toEqual({})
    expect(validateQuoteForm(filled({ saidOn: '2026-02-30' }), now, zone).saidOn).toBe('quotes.form.validation.dateInvalid')
    expect(validateQuoteForm(filled({ saidOn: '2026-07-17' }), new Date('2026-07-16T23:00:00Z'), 'Pacific/Auckland')).toEqual({})
  })

  it('limits the context', () => {
    expect(validateQuoteForm(filled({ context: 'x'.repeat(301) }), now, zone).context).toBe('quotes.form.validation.contextTooLong')
    expect(validateQuoteForm(filled({ context: 'x'.repeat(300) }), now, zone)).toEqual({})
  })

  it('builds bodies for the three attribution modes', () => {
    expect(buildQuoteBody(filled({ text: ' Hi ' }))).toEqual({ text: 'Hi' })
    expect(buildQuoteBody(filled({ attribution: 'alex', name: 'ignored', saidOn: '2026-07-01', context: ' lake ' }))).toEqual({ text: 'Never trust a duck', attributedToUserId: 'alex', saidOn: '2026-07-01', context: 'lake' })
    expect(buildQuoteBody(filled({ attribution: otherAttribution, name: ' Bob ' }))).toEqual({ text: 'Never trust a duck', attributedToName: 'Bob' })
  })

  it('fills the form from a stored quote', () => {
    const ids = ['alex', 'sam']
    expect(quoteToForm(quote({ attributedTo: member, saidOn: '2026-07-01', context: 'c' }), ids)).toEqual({ text: 'Hello', attribution: 'alex', name: '', saidOn: '2026-07-01', context: 'c' })
    expect(quoteToForm(quote({ attributedToName: 'Grandma' }), ids)).toMatchObject({ attribution: otherAttribution, name: 'Grandma' })
    expect(quoteToForm(quote(), ids)).toMatchObject({ attribution: '', name: '' })
    expect(quoteToForm(quote({ attributedTo: former }), ids)).toMatchObject({ attribution: otherAttribution, name: '' })
    expect(quoteToForm(quote({ attributedTo: { ...member, userId: 'gone' } }), ids)).toMatchObject({ attribution: otherAttribution, name: 'Alex' })
  })

  it('maps server fields', () => {
    expect(serverFieldToQuoteField('Text')).toBe('text')
    expect(serverFieldToQuoteField('attributedToName')).toBe('name')
    expect(serverFieldToQuoteField('attributedToUserId')).toBe('attribution')
    expect(serverFieldToQuoteField('saidOn')).toBe('saidOn')
    expect(serverFieldToQuoteField('search')).toBeNull()
  })

  it('maps errors to translated keys', () => {
    const keys = [quoteErrorKey({ status: 400, code: 'invalid_member' }), quoteErrorKey({ status: 403 }), quoteErrorKey({ status: 404 }), quoteErrorKey({ status: 500 })]
    expect(new Set(keys).size).toBe(4)
    for (const key of keys) {
      for (const messages of [en, nl]) {
        const value = key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown>)[part], messages)
        expect(value, key).toBeTruthy()
      }
    }
  })
})
