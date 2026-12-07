import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex } from './mockFeed'
import { mockRestaurantsApi, newRestaurantsMock, seedRestaurant } from './mockRestaurants'
import type { RestaurantsMock } from './mockRestaurants'
import { mockFestivalsApi, newFestivalsMock, seedAct, seedFestival } from './mockFestivals'
import type { FestivalsMock, StoredFestival } from './mockFestivals'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

const now = Date.parse('2026-07-15T10:00:00Z')

async function base(page: Page, role: 'Owner' | 'Admin' | 'Member', locale?: 'en' | 'nl') {
  await page.clock.setFixedTime(now)
  await mockSignedIn(page)
  if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, ['feed', 'events', 'calendar', 'trips'])])
}

async function openRestaurants(page: Page, seed: (mock: RestaurantsMock) => void = () => {}, role: 'Owner' | 'Admin' | 'Member' = 'Member') {
  const mock = newRestaurantsMock(role)
  seed(mock)
  await base(page, role)
  await mockRestaurantsApi(page, mock)
  await page.goto('/spaces/s1/restaurants', { waitUntil: 'networkidle' })
  return mock
}

async function openFestivals(page: Page, seed: (mock: FestivalsMock) => void = () => {}, path = '/spaces/s1/festivals', options: { role?: 'Owner' | 'Admin' | 'Member', locale?: 'en' | 'nl' } = {}) {
  const role = options.role ?? 'Member'
  const mock = newFestivalsMock(role)
  seed(mock)
  await base(page, role, options.locale)
  await mockFestivalsApi(page, mock)
  await page.goto(path, { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

function seedBeats(mock: FestivalsMock): StoredFestival {
  const festival = seedFestival(mock, { id: 'fest-1', name: 'Summer Beats', location: 'Dour' })
  seedAct(festival, { id: 'a1', name: 'Alpha', stage: 'Main', startsAt: '2026-08-07T16:00:00Z', endsAt: '2026-08-07T17:30:00Z' })
  seedAct(festival, { id: 'a2', name: 'Bravo', stage: 'Tent', startsAt: '2026-08-07T17:00:00Z', endsAt: '2026-08-07T18:00:00Z' })
  seedAct(festival, { id: 'a3', name: 'Charlie', stage: 'Main', startsAt: '2026-08-08T16:00:00Z', endsAt: '2026-08-08T17:00:00Z' })
  return festival
}

test.describe('restaurants', () => {
  test('shows the wishlist and the visited tab', async ({ page }) => {
    await openRestaurants(page, (mock) => {
      seedRestaurant(mock, { id: 'r1', name: 'Pizzeria Luna', cuisine: 'Italian', city: 'Ghent', priceLevel: 2 })
      seedRestaurant(mock, { id: 'r2', name: 'Sushi Ten', status: 'Visited', visitedOn: '2026-06-01', rating: 5 })
    })
    await expect(page.getByTestId('restaurant-card')).toHaveCount(1)
    await expect(page.getByTestId('restaurant-name-text')).toHaveText('Pizzeria Luna')
    await expect(page.getByTestId('restaurant-price')).toHaveAttribute('aria-label', 'Price level 2 of 4')
    await page.getByTestId('tab-visited').click()
    await expect(page.getByTestId('tab-visited')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('restaurant-name-text')).toHaveText('Sushi Ten')
    await expect(page.getByTestId('restaurant-rating')).toBeVisible()
  })

  test('shows an empty state', async ({ page }) => {
    await openRestaurants(page)
    await expect(page.getByTestId('restaurants-empty')).toContainText('No restaurants on the wishlist')
  })

  test('adds a restaurant and validates the name', async ({ page }) => {
    const mock = await openRestaurants(page)
    await page.getByTestId('add-restaurant').click()
    await page.getByTestId('save-restaurant').click()
    await expect(page.getByTestId('error-name')).toHaveText('Enter a name.')
    await page.getByTestId('restaurant-name').fill('Bistro Nord')
    await page.getByTestId('restaurant-city').fill('Antwerp')
    await page.getByTestId('price-3').click()
    await page.getByTestId('save-restaurant').click()
    await expect(page.getByTestId('restaurant-name-text')).toHaveText('Bistro Nord')
    const post = mock.calls.find((call) => call.method === 'POST')
    expect(post?.body).toMatchObject({ name: 'Bistro Nord', city: 'Antwerp', priceLevel: 3 })
  })

  test('shows the limit error from the server', async ({ page }) => {
    const mock = await openRestaurants(page)
    mock.forceError = { match: /^POST /, status: 409, code: 'limit_reached' }
    await page.getByTestId('add-restaurant').click()
    await page.getByTestId('restaurant-name').fill('Too many')
    await page.getByTestId('save-restaurant').click()
    await expect(page.getByRole('alert').filter({ hasText: 'maximum number of restaurants' })).toBeVisible()
  })

  test('toggles a favorite with aria-pressed', async ({ page }) => {
    await openRestaurants(page, (mock) => seedRestaurant(mock, { id: 'r1', name: 'Pizzeria Luna' }))
    const star = page.getByTestId('favorite')
    await expect(star).toHaveAttribute('aria-pressed', 'false')
    await star.click()
    await expect(star).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('favorite-count')).toHaveText('1')
    await star.click()
    await expect(star).toHaveAttribute('aria-pressed', 'false')
    await expect(page.getByTestId('favorite-count')).toHaveText('0')
  })

  test('searches only from two characters and filters by city', async ({ page }) => {
    const mock = await openRestaurants(page, (m) => {
      seedRestaurant(m, { id: 'r1', name: 'Pizzeria Luna', city: 'Ghent' })
      seedRestaurant(m, { id: 'r2', name: 'Burger Barn', city: 'Bruges' })
    })
    await page.getByTestId('restaurant-search').fill('p')
    await page.waitForTimeout(600)
    expect(mock.calls.some((call) => call.query.includes('search='))).toBe(false)
    await expect(page.getByTestId('restaurant-card')).toHaveCount(2)
    await page.getByTestId('restaurant-search').fill('piz')
    await expect(page.getByTestId('restaurant-card')).toHaveCount(1)
    await expect(page.getByTestId('restaurant-name-text')).toHaveText('Pizzeria Luna')
    await page.getByTestId('clear-filters').click()
    await page.getByTestId('restaurant-city-filter').fill('Bruges')
    await expect(page.getByTestId('restaurant-card')).toHaveCount(1)
    await expect(page.getByTestId('restaurant-name-text')).toHaveText('Burger Barn')
  })

  test('marks a restaurant as visited with a rating', async ({ page }) => {
    const mock = await openRestaurants(page, (m) => seedRestaurant(m, { id: 'r1', name: 'Pizzeria Luna' }))
    await page.getByTestId('mark-visited').click()
    await expect(page.getByTestId('visited-dialog')).toBeVisible()
    await page.getByTestId('visited-date').fill('2026-07-10')
    await page.getByTestId('rate-4').click()
    await expect(page.getByTestId('rate-4')).toHaveAttribute('aria-pressed', 'true')
    await page.getByTestId('save-visited').click()
    await expect(page.getByTestId('restaurants-empty')).toBeVisible()
    const put = mock.calls.find((call) => call.path.endsWith('/visited'))
    expect(put?.body).toMatchObject({ visitedOn: '2026-07-10', rating: 4 })
    await page.getByTestId('tab-visited').click()
    await expect(page.getByTestId('restaurant-rating')).toBeVisible()
  })

  test('picks a random restaurant and handles none left', async ({ page }) => {
    const mock = await openRestaurants(page, (m) => seedRestaurant(m, { id: 'r1', name: 'Pizzeria Luna' }))
    await page.getByTestId('random-pick').click()
    await expect(page.getByTestId('random-result')).toContainText('Pizzeria Luna')
    mock.randomEmpty = true
    await page.getByTestId('random-pick').click()
    await expect(page.getByTestId('random-none')).toBeVisible()
    await expect(page.getByTestId('random-result')).toHaveCount(0)
  })

  test('edits and deletes with confirmation', async ({ page }) => {
    await openRestaurants(page, (m) => seedRestaurant(m, { id: 'r1', name: 'Pizzeria Luna' }))
    await page.getByTestId('edit-restaurant').click()
    await page.getByTestId('restaurant-name').fill('Pizzeria Sole')
    await page.getByTestId('save-restaurant').click()
    await expect(page.getByTestId('restaurant-name-text')).toHaveText('Pizzeria Sole')
    await page.getByTestId('delete-restaurant').click()
    await page.getByTestId('confirm-delete-restaurant').click()
    await expect(page.getByTestId('restaurants-empty')).toBeVisible()
  })

  test('shows a load error with retry', async ({ page }) => {
    const mock = newRestaurantsMock()
    mock.failNextList = 2
    await base(page, 'Member')
    await mockRestaurantsApi(page, mock)
    await page.goto('/spaces/s1/restaurants', { waitUntil: 'networkidle' })
    await expect(page.getByRole('alert').first()).toBeVisible()
    mock.failNextList = 0
    await page.getByRole('button', { name: /try again|retry/i }).click()
    await expect(page.getByTestId('restaurants-empty')).toBeVisible()
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 800 })
    await openRestaurants(page, (m) => seedRestaurant(m, { id: 'r1', name: 'A very long restaurant name that keeps going and going without any breaks', cuisine: 'Mediterranean', city: 'Sint-Niklaas', priceLevel: 4 }))
    await noOverflow(page)
    const box = await page.getByTestId('favorite').boundingBox()
    expect(box!.height).toBeGreaterThanOrEqual(44)
    expect(box!.width).toBeGreaterThanOrEqual(44)
  })
})

test.describe('festivals', () => {
  test('lists festivals with counts and links to the detail', async ({ page }) => {
    await openFestivals(page, (mock) => {
      const festival = seedBeats(mock)
      festival.acts[0]!.wanted.add(profile.id)
    })
    await expect(page.getByTestId('festival-card')).toHaveCount(1)
    await expect(page.getByTestId('festival-counts')).toHaveText('3 acts, 1 on your schedule')
    await page.getByTestId('festival-link').click()
    await expect(page.getByTestId('festival-title')).toHaveText('Summer Beats')
  })

  test('shows an empty state and validates the length of a festival', async ({ page }) => {
    await openFestivals(page)
    await expect(page.getByTestId('festivals-empty')).toBeVisible()
    await page.getByTestId('add-festival').click()
    await page.getByTestId('save-festival').click()
    await expect(page.getByTestId('error-name')).toBeVisible()
    await page.getByTestId('festival-name').fill('Long one')
    await page.getByTestId('festival-start').fill('2026-08-01')
    await page.getByTestId('festival-end').fill('2026-08-20')
    await page.getByTestId('save-festival').click()
    await expect(page.getByTestId('error-end')).toHaveText('A festival can last at most 14 days.')
    await page.getByTestId('festival-end').fill('2026-08-03')
    await page.getByTestId('save-festival').click()
    await expect(page.getByTestId('festival-title')).toHaveText('Long one')
  })

  test('shows days and filters by stage', async ({ page }) => {
    await openFestivals(page, seedBeats, '/spaces/s1/festivals/fest-1')
    await expect(page.getByTestId('day-tabs').getByRole('button')).toHaveCount(3)
    await expect(page.getByTestId('act')).toHaveCount(2)
    await page.getByTestId('stage-Tent').click()
    await expect(page.getByTestId('act')).toHaveCount(1)
    await expect(page.getByTestId('act-name-text')).toHaveText('Bravo')
    await page.getByTestId('stage-all').click()
    await page.getByTestId('day-2026-08-08').click()
    await expect(page.getByTestId('act-name-text')).toHaveText('Charlie')
  })

  test('warns when two wanted acts overlap and announces it', async ({ page }) => {
    await openFestivals(page, seedBeats, '/spaces/s1/festivals/fest-1')
    const first = page.locator('[data-act-id="a1"]')
    const second = page.locator('[data-act-id="a2"]')
    await first.getByTestId('want-act').click()
    await expect(first.getByTestId('want-act')).toHaveAttribute('aria-pressed', 'true')
    await expect(first.getByTestId('clash-badge')).toHaveCount(0)
    await second.getByTestId('want-act').click()
    await expect(second.getByTestId('clash-badge')).toHaveText('Overlaps with Alpha')
    await expect(first.getByTestId('clash-badge')).toHaveText('Overlaps with Bravo')
    await expect(page.getByTestId('live-status')).toContainText('Overlaps with Alpha')
    await expect(second.getByTestId('clash-region')).toHaveAttribute('aria-live', 'polite')
    await second.getByTestId('want-act').click()
    await expect(first.getByTestId('clash-badge')).toHaveCount(0)
  })

  test('shows my schedule and the group view', async ({ page }) => {
    await openFestivals(page, (mock) => {
      const festival = seedBeats(mock)
      festival.acts[0]!.wanted.add(profile.id)
      festival.acts[0]!.wanted.add(alex.userId)
      festival.acts[2]!.wanted.add(alex.userId)
    }, '/spaces/s1/festivals/fest-1')
    await page.getByTestId('view-mine').click()
    await expect(page.getByTestId('view-mine')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('act')).toHaveCount(1)
    await expect(page.getByTestId('act-name-text')).toHaveText('Alpha')
    await page.getByTestId('view-group').click()
    await expect(page.getByTestId('group-row')).toHaveCount(2)
    await expect(page.locator('[data-act-id="a1"]').getByTestId('group-people')).toContainText('Alex')
    await expect(page.locator('[data-act-id="a2"]').getByTestId('group-nobody')).toBeVisible()
  })

  test('shows an empty schedule', async ({ page }) => {
    await openFestivals(page, seedBeats, '/spaces/s1/festivals/fest-1?view=mine')
    await expect(page.getByTestId('mine-empty')).toBeVisible()
  })

  test('lets the creator add, edit and delete an act', async ({ page }) => {
    const mock = await openFestivals(page, seedBeats, '/spaces/s1/festivals/fest-1')
    await page.getByTestId('add-act').click()
    await page.getByTestId('save-act').click()
    await expect(page.getByTestId('error-name')).toBeVisible()
    await page.getByTestId('act-name').fill('Delta')
    await page.getByTestId('save-act').click()
    await expect(page.getByTestId('act-name-text').filter({ hasText: 'Delta' })).toBeVisible()
    expect(mock.calls.some((call) => call.method === 'POST' && call.path.endsWith('/acts'))).toBe(true)
    const row = page.getByTestId('act').filter({ hasText: 'Delta' })
    await row.getByTestId('delete-act').click()
    await row.getByTestId('confirm-delete-act').click()
    await expect(page.getByTestId('act-name-text').filter({ hasText: 'Delta' })).toHaveCount(0)
  })

  test('hides management for a member who did not create the festival', async ({ page }) => {
    await openFestivals(page, (mock) => seedFestival(mock, { id: 'fest-1', name: 'Theirs', createdBy: { userId: alex.userId, displayName: 'Alex', hasAvatar: false } as never }), '/spaces/s1/festivals/fest-1')
    await expect(page.getByTestId('festival-title')).toHaveText('Theirs')
    await expect(page.getByTestId('edit-festival')).toHaveCount(0)
    await expect(page.getByTestId('add-act')).toBeVisible()
  })

  test('shows not found', async ({ page }) => {
    await openFestivals(page, () => {}, '/spaces/s1/festivals/nope')
    await expect(page.getByTestId('festival-not-found')).toBeVisible()
  })

  test('is available in Dutch', async ({ page }) => {
    await openFestivals(page, seedBeats, '/spaces/s1/festivals/fest-1', { locale: 'nl' })
    await expect(page.getByTestId('view-mine')).toContainText('Mijn schema')
    await page.locator('[data-act-id="a1"]').getByTestId('want-act').click()
    await page.locator('[data-act-id="a2"]').getByTestId('want-act').click()
    await expect(page.locator('[data-act-id="a2"]').getByTestId('clash-badge')).toHaveText('Overlapt met Alpha')
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 800 })
    await openFestivals(page, (mock) => {
      const festival = seedBeats(mock)
      festival.name = 'A festival with a really long name that wraps around the screen'
    }, '/spaces/s1/festivals/fest-1')
    await noOverflow(page)
    const box = await page.locator('[data-act-id="a1"]').getByTestId('want-act').boundingBox()
    expect(box!.height).toBeGreaterThanOrEqual(44)
  })
})
