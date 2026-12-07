import { describe, expect, it } from 'vitest'
import type { FestivalAct } from '../../app/utils/festivals'
import {
  actsOverlap, applyWant, buildActBody, buildFestivalBody, clashNames, computeClashes, defaultDay, emptyActForm, emptyFestivalForm, festivalDayKeys,
  filterActs, groupByDay, normalizeActs, normalizeGroup, scheduleDays, stagesOf, validateActForm, validateFestivalForm, withLocalClashes,
} from '../../app/utils/festivals'
import { applyRestaurantFavorite, effectiveRestaurantSearch, hasRestaurantFilters, priceText, ratingText, restaurantQuery, defaultRestaurantFilters } from '../../app/utils/restaurants'
import type { Restaurant } from '../../app/utils/restaurants'

const zone = 'Europe/Brussels'

function act(id: string, startsAt: string, endsAt: string | null, extra: Partial<FestivalAct> = {}): FestivalAct {
  return { id, festivalId: 'f', name: id.toUpperCase(), stage: null, startsAt, endsAt, notes: null, wantCount: 0, wantedByMe: false, clashes: [], ...extra }
}

describe('act clashes', () => {
  it('overlaps only when the times really intersect', () => {
    expect(actsOverlap(act('a', '2026-08-07T16:00:00Z', '2026-08-07T17:00:00Z'), act('b', '2026-08-07T16:30:00Z', '2026-08-07T17:30:00Z'))).toBe(true)
    expect(actsOverlap(act('a', '2026-08-07T16:00:00Z', '2026-08-07T17:00:00Z'), act('b', '2026-08-07T17:00:00Z', '2026-08-07T18:00:00Z'))).toBe(false)
  })

  it('treats a missing end as one hour', () => {
    expect(actsOverlap(act('a', '2026-08-07T16:00:00Z', null), act('b', '2026-08-07T16:59:00Z', null))).toBe(true)
    expect(actsOverlap(act('a', '2026-08-07T16:00:00Z', null), act('b', '2026-08-07T17:00:00Z', null))).toBe(false)
  })

  it('computes clashes between wanted acts only', () => {
    const acts = [
      act('a', '2026-08-07T16:00:00Z', '2026-08-07T17:00:00Z', { wantedByMe: true }),
      act('b', '2026-08-07T16:30:00Z', '2026-08-07T17:30:00Z', { wantedByMe: true }),
      act('c', '2026-08-07T16:30:00Z', '2026-08-07T17:30:00Z'),
    ]
    const clashes = computeClashes(acts)
    expect(clashes.get('a')).toEqual(['b'])
    expect(clashes.get('b')).toEqual(['a'])
    expect(clashes.has('c')).toBe(false)
    expect(clashNames(withLocalClashes(acts)[0]!, acts)).toEqual(['B'])
  })

  it('applies a want optimistically and updates the count and clashes', () => {
    const acts = [
      act('a', '2026-08-07T16:00:00Z', '2026-08-07T17:00:00Z', { wantedByMe: true, wantCount: 1 }),
      act('b', '2026-08-07T16:30:00Z', '2026-08-07T17:30:00Z', { wantCount: 2 }),
    ]
    const next = applyWant(acts, 'b', true)
    expect(next[1]).toMatchObject({ wantedByMe: true, wantCount: 3, clashes: ['a'] })
    expect(next[0]!.clashes).toEqual(['b'])
    const back = applyWant(next, 'b', false)
    expect(back[1]).toMatchObject({ wantedByMe: false, wantCount: 2 })
    expect(back[0]!.clashes).toEqual([])
  })
})

describe('days and filters', () => {
  const acts = [
    act('a', '2026-08-07T16:00:00Z', null, { stage: 'Main', wantedByMe: true }),
    act('b', '2026-08-07T22:30:00Z', null, { stage: 'Tent' }),
    act('c', '2026-08-08T16:00:00Z', null, { stage: 'Main' }),
  ]

  it('lists the festival days and rejects festivals that are too long', () => {
    expect(festivalDayKeys('2026-08-07', '2026-08-09')).toEqual(['2026-08-07', '2026-08-08', '2026-08-09'])
    expect(festivalDayKeys('2026-08-01', '2026-08-20')).toEqual([])
  })

  it('keeps acts after local midnight on the right day', () => {
    const late = [act('x', '2026-08-07T22:30:00Z', null)]
    expect(groupByDay(late, zone).map((entry) => entry.day)).toEqual(['2026-08-08'])
  })

  it('adds days that only exist in the schedule', () => {
    expect(scheduleDays({ startDate: '2026-08-07', endDate: '2026-08-07' }, [act('z', '2026-08-10T12:00:00Z', null)], zone)).toEqual(['2026-08-07', '2026-08-10'])
  })

  it('filters by day, stage and my schedule', () => {
    expect(filterActs(acts, { day: '2026-08-07', stage: null, view: 'all' }, zone).map((entry) => entry.id)).toEqual(['a'])
    expect(filterActs(acts, { day: null, stage: 'Main', view: 'all' }, zone).map((entry) => entry.id)).toEqual(['a', 'c'])
    expect(filterActs(acts, { day: null, stage: null, view: 'mine' }, zone).map((entry) => entry.id)).toEqual(['a'])
    expect(stagesOf(acts)).toEqual(['Main', 'Tent'])
  })

  it('picks today during the festival and the first day otherwise', () => {
    const days = ['2026-08-07', '2026-08-08']
    expect(defaultDay(days, '2026-08-08')).toBe('2026-08-08')
    expect(defaultDay(days, '2026-07-01')).toBe('2026-08-07')
    expect(defaultDay([], '2026-07-01')).toBeNull()
  })
})

describe('normalising loose responses', () => {
  it('accepts arrays and wrapped lists', () => {
    expect(normalizeActs([{ id: 'a', name: 'A', startsAt: 'x' }])[0]).toMatchObject({ clashes: [], wantCount: 0, wantedByMe: false })
    expect(normalizeActs({ acts: [{ id: 'a' }] })).toHaveLength(1)
    expect(normalizeActs(null)).toEqual([])
    expect(normalizeGroup({ items: [{ actId: 'a', users: [{ userId: 'u' }] }, { nothing: true }] })).toEqual([{ actId: 'a', users: [{ userId: 'u' }] }])
  })
})

describe('festival and act forms', () => {
  it('validates festival names and dates', () => {
    const form = { ...emptyFestivalForm(), name: 'Beats', startDate: '2026-08-01', endDate: '2026-08-20' }
    expect(validateFestivalForm(form).endDate).toBe('festivals.form.validation.tooLong')
    expect(validateFestivalForm({ ...form, endDate: '2026-07-01' }).endDate).toBe('festivals.form.validation.endBeforeStart')
    expect(validateFestivalForm({ ...form, name: '' }).name).toBe('festivals.form.validation.nameRequired')
    expect(validateFestivalForm({ ...form, endDate: '2026-08-03' })).toEqual({})
    expect(buildFestivalBody({ ...form, endDate: '2026-08-03', location: '  Dour ' })).toMatchObject({ name: 'Beats', location: 'Dour', url: null })
  })

  it('validates acts and converts local time to UTC', () => {
    const form = { ...emptyActForm('2026-08-07'), name: 'Alpha', endsAt: '2026-08-07T17:00' }
    expect(validateActForm(form, zone).endsAt).toBe('festivals.acts.validation.endBeforeStart')
    const valid = { ...form, endsAt: '2026-08-07T20:00' }
    expect(validateActForm(valid, zone)).toEqual({})
    expect(buildActBody(valid, zone)).toMatchObject({ startsAt: '2026-08-07T16:00:00.000Z', endsAt: '2026-08-07T18:00:00.000Z' })
    expect(validateActForm({ ...form, name: ' ', startsAt: '' }, zone)).toMatchObject({ name: 'festivals.acts.validation.nameRequired', startsAt: 'festivals.acts.validation.startRequired' })
  })
})

describe('restaurant helpers', () => {
  it('only searches from two characters', () => {
    expect(effectiveRestaurantSearch(' a ')).toBe('')
    expect(effectiveRestaurantSearch(' pi ')).toBe('pi')
    expect(restaurantQuery({ ...defaultRestaurantFilters(), search: 'p' })).not.toContain('search=')
    const query = restaurantQuery({ status: 'Visited', search: 'piz', city: ' Ghent ', favorites: true }, 'cur')
    expect(query).toContain('status=Visited')
    expect(query).toContain('search=piz')
    expect(query).toContain('city=Ghent')
    expect(query).toContain('favorites=true')
    expect(query).toContain('cursor=cur')
  })

  it('detects active filters', () => {
    expect(hasRestaurantFilters(defaultRestaurantFilters())).toBe(false)
    expect(hasRestaurantFilters({ ...defaultRestaurantFilters(), favorites: true })).toBe(true)
  })

  it('formats price and rating and applies a favorite', () => {
    expect(priceText(3)).toBe('€€€')
    expect(priceText(null)).toBe('')
    expect(ratingText(4)).toBe('★★★★☆')
    const item = { favoriteCount: 1, favoritedByMe: false } as Restaurant
    expect(applyRestaurantFavorite(item, true)).toMatchObject({ favoriteCount: 2, favoritedByMe: true })
    expect(applyRestaurantFavorite({ ...item, favoriteCount: 0, favoritedByMe: true }, false)).toMatchObject({ favoriteCount: 0, favoritedByMe: false })
  })
})
