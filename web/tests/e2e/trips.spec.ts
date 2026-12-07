import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, sam } from './mockFeed'
import { mockTripsApi, newTripsMock, seedTrip, tripsNow } from './mockTrips'
import type { SeedTrip, TripsMock } from './mockTrips'
import { mockCalendarApi, newCalendarMock } from './mockCalendar'
import { makeNotification, mockNotifications } from './mockNotifications'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  path?: string
  seed?: (mock: TripsMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<TripsMock> {
  const role = options.role ?? 'Member'
  const mock = newTripsMock(role)
  options.seed?.(mock)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'calendar', 'trips'])])
  await mockTripsApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/trips', { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main summary, main input:not([type=checkbox]):not([type=radio]):not([type=hidden]), main textarea'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
      .map((element) => ({ text: (element.textContent ?? element.getAttribute('aria-label') ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

const me = jamie.userId
const lastCall = (mock: TripsMock, method: string, pattern: RegExp) => mock.calls.filter((call) => call.method === method && pattern.test(call.path)).at(-1)

const rome: SeedTrip = {
  id: 't1',
  name: 'Rome weekend',
  destination: 'Rome, Italy',
  startDate: '2026-08-01',
  endDate: '2026-08-03',
  description: 'Pasta and ruins',
  status: 'Booked',
  participants: [me, alex.userId],
  createdBy: me,
  itinerary: [
    { id: 'i1', day: '2026-08-01', title: 'Arrive', startTime: '10:00', kind: 'Transport' },
    { id: 'i2', day: '2026-08-02', title: 'Colosseum', startTime: '09:00', kind: 'Activity', location: 'Piazza del Colosseo' },
    { id: 'i3', day: '2026-08-02', title: 'Lunch', kind: 'Food' },
    { id: 'i4', day: '2026-08-02', title: 'Gelato', kind: 'Food' },
  ],
}

test.describe('trip list', () => {
  test('shows upcoming trips with destination, dates, countdown and status', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedTrip(mock, rome)
        seedTrip(mock, { id: 't2', name: 'Ardennes cabin', startDate: '2026-06-01', endDate: '2026-06-03', participants: [me] })
      },
    })
    await expect(page.getByRole('heading', { level: 2, name: 'Trips' })).toBeVisible()
    await expect(page.getByTestId('tab-upcoming')).toHaveAttribute('aria-pressed', 'true')
    const card = page.getByTestId('trip-card')
    await expect(card).toHaveCount(1)
    await expect(card).toContainText('Rome weekend')
    await expect(page.getByTestId('trip-destination')).toHaveText('Rome, Italy')
    await expect(page.getByTestId('trip-dates')).toContainText('1')
    await expect(page.getByTestId('trip-dates')).toContainText('2026')
    await expect(page.getByTestId('trip-status')).toHaveText('Booked')
    await expect(page.getByTestId('trip-countdown')).toHaveText('In 17 days')
    await expect(page.getByTestId('tab-past')).toContainText('(1)')
  })

  test('switches to past trips and keeps the tab in the address', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedTrip(mock, rome)
        seedTrip(mock, { id: 't2', name: 'Ardennes cabin', startDate: '2026-06-01', endDate: '2026-06-03' })
      },
    })
    await page.getByTestId('tab-past').click()
    await expect(page).toHaveURL(/tab=past/)
    await expect(page.getByTestId('trip-card')).toContainText('Ardennes cabin')
    await expect(page.getByTestId('trip-status')).toHaveText('Done')
  })

  test('has an empty state and an error state with retry', async ({ page }) => {
    await open(page, { seed: (mock) => { mock.failNextList = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load the trips')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('trips-empty')).toContainText('No upcoming trips')
  })

  test('links to the trip and to the new trip form', async ({ page }) => {
    await open(page, { seed: (mock) => { seedTrip(mock, rome) } })
    await page.getByTestId('trip-link').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/trips\/t1$/)
    await expect(page.getByTestId('trip-title')).toHaveText('Rome weekend')
    await page.getByTestId('back-to-trips').click()
    await page.getByTestId('new-trip').click()
    await expect(page).toHaveURL(/\/trips\/new$/)
  })

  test('is reachable from the space home', async ({ page }) => {
    await open(page, { path: '/spaces/s1' })
    await page.getByTestId('module-tile').filter({ hasText: 'Trips' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/trips$/)
  })

  test('fits a 375px screen with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { seed: (mock) => { seedTrip(mock, rome) } })
    await expect(page.getByTestId('trip-card')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })

  test('renders in Dutch', async ({ page }) => {
    await open(page, { locale: 'nl', seed: (mock) => { seedTrip(mock, rome) } })
    await expect(page.getByRole('heading', { level: 2, name: 'Reizen' })).toBeVisible()
    await expect(page.getByTestId('trip-countdown')).toHaveText('Over 17 dagen')
    await expect(page.getByTestId('new-trip')).toHaveText('Nieuwe reis')
    await expect(page.getByTestId('trip-status')).toHaveText('Geboekt')
  })
})

test.describe('new trip', () => {
  test('validates and creates a trip', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/new' })
    await page.getByTestId('submit-trip').click()
    await expect(page.getByTestId('error-name')).toContainText('Give the trip a name')
    await page.getByTestId('trip-name').fill('Lisbon')
    await page.getByTestId('trip-start').fill('2026-09-10')
    await page.getByTestId('trip-end').fill('2026-09-08')
    await page.getByTestId('submit-trip').click()
    await expect(page.getByTestId('error-end')).toContainText('cannot be before')
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)

    await page.getByTestId('trip-end').fill('2026-09-14')
    await page.getByTestId('trip-destination-input').fill('Portugal')
    await page.getByTestId('trip-budget').fill('1.250,50')
    await page.getByTestId('submit-trip').click()
    await expect(page).toHaveURL(/\/trips\/trip-new-\d+$/)
    await expect(page.getByTestId('trip-title')).toHaveText('Lisbon')
    const create = lastCall(mock, 'POST', /^trips$/)!
    expect(create.body).toMatchObject({ name: 'Lisbon', destination: 'Portugal', startDate: '2026-09-10', endDate: '2026-09-14', budgetCents: 125050, currency: 'EUR' })
  })

  test('shows server validation errors next to the field', async ({ page }) => {
    await open(page, { path: '/spaces/s1/trips/new', seed: (mock) => { mock.forceError = { match: /^POST trips$/, status: 400, code: 'validation_failed', errors: { Name: ['Name already used.'] } } } })
    await page.getByTestId('trip-name').fill('Lisbon')
    await page.getByTestId('submit-trip').click()
    await expect(page.getByTestId('error-name')).toHaveText('Name already used.')
  })

  test('explains the space limit', async ({ page }) => {
    await open(page, { path: '/spaces/s1/trips/new', seed: (mock) => { mock.forceError = { match: /^POST trips$/, status: 409, code: 'limit_reached' } } })
    await page.getByTestId('trip-name').fill('Lisbon')
    await page.getByTestId('submit-trip').click()
    await expect(page.getByTestId('form-error')).toContainText('reached its limit')
  })

  test('fits a 375px screen with 16px inputs', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: '/spaces/s1/trips/new' })
    await noOverflow(page)
    await tapTargetsOk(page)
    const sizes = await page.locator('main input, main select, main textarea').evaluateAll((nodes) => nodes.map((node) => parseFloat(getComputedStyle(node).fontSize)))
    expect(Math.min(...sizes)).toBeGreaterThanOrEqual(16)
  })
})

test.describe('trip overview', () => {
  test('shows dates, countdown, participants and stats', async ({ page }) => {
    await open(page, { path: '/spaces/s1/trips/t1', seed: (mock) => { seedTrip(mock, rome) } })
    await expect(page.getByTestId('trip-title')).toHaveText('Rome weekend')
    await expect(page.getByTestId('overview-dates')).toContainText('(3 days)')
    await expect(page.getByTestId('overview-countdown')).toHaveText('In 17 days')
    await expect(page.getByTestId('participant')).toHaveCount(2)
    await expect(page.getByTestId('trip-stats')).toContainText('4 itinerary items')
    await expect(page.getByTestId('trip-description')).toHaveText('Pasta and ruins')
    await expect(page.getByTestId('section-overview')).toHaveAttribute('aria-current', 'page')
  })

  test('joins and leaves', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, { ...rome, participants: [alex.userId], createdBy: alex.userId }) } })
    await expect(page.getByTestId('participant')).toHaveCount(1)
    await page.getByTestId('join-trip').click()
    await expect(page.getByTestId('participant')).toHaveCount(2)
    expect(lastCall(mock, 'PUT', /participants/)!.path).toBe(`trips/t1/participants/${me}`)
    await expect(page.getByTestId('live-status')).toHaveText('You joined the trip.')
    await page.getByTestId('leave-trip').click()
    await expect(page.getByTestId('participant')).toHaveCount(1)
    expect(lastCall(mock, 'DELETE', /participants/)!.path).toBe(`trips/t1/participants/${me}`)
  })

  test('lets a manager add and remove members', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByTestId('add-participant').selectOption(sam.userId)
    await page.getByTestId('add-participant-submit').click()
    await expect(page.getByTestId('participant')).toHaveCount(3)
    expect(lastCall(mock, 'PUT', /participants/)!.path).toBe(`trips/t1/participants/${sam.userId}`)
    await page.getByRole('button', { name: 'Remove Sam from this trip' }).click()
    await expect(page.getByTestId('participant')).toHaveCount(2)
  })

  test('hides management for a plain member who did not create the trip', async ({ page }) => {
    await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, { ...rome, createdBy: alex.userId }) } })
    await expect(page.getByTestId('delete-trip')).toHaveCount(0)
    await expect(page.getByTestId('add-participant')).toHaveCount(0)
  })

  test('edits the trip', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByTestId('edit-trip').click()
    await page.getByTestId('trip-name').fill('Rome long weekend')
    await page.getByTestId('trip-end').fill('2026-08-04')
    await page.getByTestId('submit-trip').click()
    await expect(page.getByTestId('trip-title')).toHaveText('Rome long weekend')
    await expect(page.getByTestId('overview-dates')).toContainText('(4 days)')
    expect(lastCall(mock, 'PUT', /^trips\/t1$/)!.body).toMatchObject({ name: 'Rome long weekend', endDate: '2026-08-04', status: 'Booked' })
  })

  test('cancels a trip after confirming', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByTestId('cancel-trip').click()
    await expect(page.getByTestId('cancel-confirm')).toContainText('Cancel “Rome weekend”?')
    await page.getByTestId('confirm-cancel').click()
    await expect(page.getByTestId('trip-status')).toHaveText('Cancelled')
    expect(lastCall(mock, 'POST', /cancel$/)).toBeTruthy()
    await expect(page.getByTestId('cancel-trip')).toHaveCount(0)
  })

  test('deletes a trip after confirming and returns to the list', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByTestId('delete-trip').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/trips$/)
    expect(lastCall(mock, 'DELETE', /^trips\/t1$/)).toBeTruthy()
    await expect(page.getByTestId('trips-empty')).toBeVisible()
  })

  test('has a not found state', async ({ page }) => {
    await open(page, { path: '/spaces/s1/trips/missing' })
    await expect(page.getByTestId('trip-not-found')).toContainText('Trip not found')
  })

  test('fits a 375px screen with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: '/spaces/s1/trips/t1', seed: (seed) => { seedTrip(seed, rome) } })
    await expect(page.getByTestId('trip-title')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('itinerary', () => {
  const itinerary = '/spaces/s1/trips/t1?tab=itinerary'
  const sections = (page: Page) => page.getByTestId('itinerary-day-section')
  const day = (page: Page, key: string) => page.locator(`[data-testid="itinerary-day-section"][data-day="${key}"]`)

  test('shows every trip day with its items in time order and kind labels', async ({ page }) => {
    await open(page, { path: itinerary, seed: (mock) => { seedTrip(mock, rome) } })
    await expect(sections(page)).toHaveCount(3)
    await expect(sections(page).first()).toContainText('Day 1')
    const first = day(page, '2026-08-01')
    await expect(first.getByTestId('itinerary-item')).toHaveCount(1)
    await expect(first).toContainText('Transport')
    await expect(first.getByTestId('itinerary-time')).toHaveText('10:00')
    const second = day(page, '2026-08-02')
    await expect(second.getByTestId('itinerary-item-title')).toHaveText(['Colosseum', 'Lunch', 'Gelato'])
    await expect(second).toContainText('Piazza del Colosseo')
    await expect(day(page, '2026-08-03').getByTestId('day-empty')).toBeVisible()
    await expect(first.locator('svg').first()).toBeVisible()
  })

  test('adds an item to a day inline', async ({ page }) => {
    const mock = await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome) } })
    const third = day(page, '2026-08-03')
    await third.getByTestId('add-to-day').click()
    await expect(page.getByTestId('itinerary-title')).toBeFocused()
    await page.getByTestId('save-itinerary').click()
    await expect(page.getByTestId('error-title')).toContainText('Give the item a title')
    await page.getByTestId('itinerary-title').fill('Flight home')
    await page.getByTestId('kind-Transport').click()
    await page.getByTestId('itinerary-start').fill('18:30')
    await page.getByTestId('save-itinerary').click()
    await expect(third.getByTestId('itinerary-item-title')).toHaveText('Flight home')
    await expect(third).toContainText('Transport')
    await expect(page.getByTestId('live-status')).toHaveText('Flight home added.')
    expect(lastCall(mock, 'POST', /itinerary$/)!.body).toMatchObject({ day: '2026-08-03', title: 'Flight home', kind: 'Transport', startTime: '18:30', endTime: null })
  })

  test('rejects an end time before the start time and shows server errors', async ({ page }) => {
    await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome) } })
    const third = day(page, '2026-08-03')
    await third.getByTestId('add-to-day').click()
    await page.getByTestId('itinerary-title').fill('Museum')
    await page.getByTestId('itinerary-start').fill('15:00')
    await page.getByTestId('itinerary-end').fill('14:00')
    await page.getByTestId('save-itinerary').click()
    await expect(page.getByTestId('error-end')).toContainText('cannot be before')
  })

  test('edits and deletes an item', async ({ page }) => {
    const mock = await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByRole('button', { name: 'Edit Lunch' }).click()
    await page.getByTestId('itinerary-title').fill('Long lunch')
    await page.getByTestId('save-itinerary').click()
    await expect(day(page, '2026-08-02').getByTestId('itinerary-item-title')).toHaveText(['Colosseum', 'Long lunch', 'Gelato'])
    expect(lastCall(mock, 'PUT', /itinerary\/i3$/)!.body).toMatchObject({ title: 'Long lunch', day: '2026-08-02' })
    await page.getByRole('button', { name: 'Delete Gelato' }).click()
    await page.getByRole('button', { name: 'Confirm deleting Gelato' }).click()
    await expect(day(page, '2026-08-02').getByTestId('itinerary-item-title')).toHaveText(['Colosseum', 'Long lunch'])
    expect(lastCall(mock, 'DELETE', /itinerary\/i4$/)).toBeTruthy()
  })

  test('reorders with the Up and Down buttons and announces it', async ({ page }) => {
    const mock = await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome) } })
    const second = day(page, '2026-08-02')
    await second.getByRole('button', { name: 'Move Gelato up' }).click()
    await expect(second.getByTestId('itinerary-item-title')).toHaveText(['Colosseum', 'Gelato', 'Lunch'])
    expect(lastCall(mock, 'POST', /reorder$/)!.body).toEqual({ day: '2026-08-02', itemIds: ['i2', 'i4', 'i3'] })
    await expect(page.getByTestId('live-status')).toHaveText('Gelato moved to position 2 of 3.')
    await expect(second.getByRole('button', { name: 'Move Colosseum up' })).toBeDisabled()
  })

  test('reorders by dragging', async ({ page }) => {
    const mock = await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome) } })
    const second = day(page, '2026-08-02')
    await second.locator('[data-item-id="i4"]').dragTo(second.locator('[data-item-id="i3"]'))
    expect(lastCall(mock, 'POST', /reorder$/)!.body).toEqual({ day: '2026-08-02', itemIds: ['i2', 'i4', 'i3'] })
  })

  test('puts the order back when moving fails', async ({ page }) => {
    await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome); seed.failNextReorder = 1 } })
    const second = day(page, '2026-08-02')
    await second.getByRole('button', { name: 'Move Gelato up' }).click()
    await expect(page.getByTestId('itinerary-error')).toContainText('Could not move the item')
    await expect(second.getByTestId('itinerary-item-title')).toHaveText(['Colosseum', 'Lunch', 'Gelato'])
  })

  test('is read-only for people who did not join the trip', async ({ page }) => {
    await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, { ...rome, participants: [alex.userId], createdBy: alex.userId }) } })
    await expect(page.getByTestId('itinerary-readonly')).toBeVisible()
    await expect(page.getByTestId('add-to-day')).toHaveCount(0)
    await expect(page.getByTestId('edit-itinerary-item')).toHaveCount(0)
  })

  test('lets a trip without dates collect days', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/trips/t9?tab=itinerary', seed: (seed) => { seedTrip(seed, { id: 't9', name: 'Someday', participants: [me] }) } })
    await expect(page.getByTestId('itinerary-empty')).toContainText('no dates')
    await page.getByTestId('new-day').fill('2026-10-10')
    await page.getByTestId('add-day').click()
    await page.getByTestId('itinerary-title').fill('Wake up in Paris')
    await page.getByTestId('save-itinerary').click()
    await expect(sections(page)).toHaveCount(1)
    await expect(page.getByTestId('itinerary-item-title')).toHaveText('Wake up in Paris')
    expect(lastCall(mock, 'POST', /itinerary$/)!.body).toMatchObject({ day: '2026-10-10' })
  })

  test('has loading error state with retry', async ({ page }) => {
    await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome); seed.failNextItinerary = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load the itinerary')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(sections(page)).toHaveCount(3)
  })

  test('fits a 375px screen with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: itinerary, seed: (seed) => { seedTrip(seed, rome) } })
    await expect(sections(page).first()).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    await day(page, '2026-08-03').getByTestId('add-to-day').click()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('calendar, notifications and preferences', () => {
  test('shows trips, trip plans and festivals with their own icon and text label', async ({ page }) => {
    const mock = newCalendarMock('Member')
    mock.items.push(
      { type: 'trip', id: 't1', spaceId: 's1', title: 'Rome weekend', start: '2026-07-18', end: '2026-07-21' },
      { type: 'trip_item', id: 'i1', spaceId: 's1', title: 'Colosseum', start: '2026-07-19T07:00:00Z', end: '2026-07-19T09:00:00Z', tripId: 't1' },
      { type: 'festival', id: 'f1', spaceId: 's1', title: 'Rock Werchter', start: '2026-07-18', end: '2026-07-20' },
      { type: 'event', id: 'ev1', spaceId: 's1', title: 'Barbecue', start: '2026-07-18T16:00:00Z', end: null },
    )
    await page.clock.setFixedTime(tripsNow)
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'events', 'calendar', 'trips'])])
    await mockCalendarApi(page, mock)
    await page.goto('/calendar', { waitUntil: 'networkidle' })
    await page.getByTestId('view-agenda').click()
    const row = (type: string) => page.locator(`[data-testid="calendar-item"][data-type="${type}"]`)
    await expect(row('trip').first()).toContainText('Trip')
    await expect(row('trip').first()).toContainText('Rome weekend')
    await expect(row('trip').first()).toHaveAttribute('href', '/spaces/s1/trips/t1')
    await expect(row('trip_item')).toContainText('Trip plan')
    await expect(row('trip_item')).toHaveAttribute('href', '/spaces/s1/trips/t1?tab=itinerary')
    await expect(row('festival').first()).toContainText('Festival')
    await expect(row('festival').first()).toHaveAttribute('href', '/spaces/s1/festivals/f1')
    const paths = await Promise.all(['event', 'trip', 'trip_item', 'festival'].map((type) => row(type).first().locator('svg path').first().getAttribute('d')))
    expect(new Set(paths).size).toBe(4)
  })

  test('lets people filter trips off the calendar', async ({ page }) => {
    const mock = newCalendarMock('Member')
    mock.items.push(
      { type: 'trip', id: 't1', spaceId: 's1', title: 'Rome weekend', start: '2026-07-18', end: '2026-07-21' },
      { type: 'event', id: 'ev1', spaceId: 's1', title: 'Barbecue', start: '2026-07-18T16:00:00Z', end: null },
    )
    await page.clock.setFixedTime(tripsNow)
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'events', 'calendar', 'trips'])])
    await mockCalendarApi(page, mock)
    await page.goto('/calendar', { waitUntil: 'networkidle' })
    await page.getByTestId('view-agenda').click()
    await expect(page.locator('[data-testid="calendar-item"][data-type="trip"]').first()).toBeVisible()
    await page.getByTestId('filter-trip').click()
    await expect(page.locator('[data-testid="calendar-item"][data-type="trip"]')).toHaveCount(0)
    await expect(page.locator('[data-testid="calendar-item"][data-type="event"]')).toHaveCount(1)
  })

  test('describes trip notifications in English and links to the trip', async ({ page }) => {
    await mockSignedIn(page)
    await mockNotifications(page, [
      makeNotification({ id: 'n1', type: 'trip.invited', spaceId: 's1', payload: { tripId: 't1', tripName: 'Rome weekend', invitedBy: 'Alex', spaceName: 'Beach house' } }),
      makeNotification({ id: 'n2', type: 'trip.updated', spaceId: 's1', payload: { tripId: 't1', tripName: 'Rome weekend', spaceName: 'Beach house' } }),
      makeNotification({ id: 'n3', type: 'trip.reminder', spaceId: 's1', payload: { tripId: 't1', tripName: 'Rome weekend', daysBefore: 7, spaceName: 'Beach house' } }),
    ])
    await page.route('**/api/spaces/**', (route) => route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' }))
    await page.goto('/notifications', { waitUntil: 'networkidle' })
    const rows = page.getByTestId('notification-item')
    await expect(rows.filter({ hasText: 'Alex added you to the trip “Rome weekend” in Beach house.' })).toHaveCount(1)
    await expect(rows.filter({ hasText: 'The trip “Rome weekend” in Beach house was updated.' })).toHaveCount(1)
    await expect(rows.filter({ hasText: 'Your trip “Rome weekend” starts in 7 days in Beach house.' })).toHaveCount(1)
  })

  test('describes trip notifications in Dutch', async ({ page }) => {
    await mockSignedIn(page)
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: 'nl' } }))
    await mockNotifications(page, [
      makeNotification({ id: 'n1', type: 'trip.invited', spaceId: 's1', payload: { tripId: 't1', tripName: 'Rome weekend', invitedBy: 'Alex', spaceName: 'Beach house' } }),
    ])
    await page.route('**/api/spaces/**', (route) => route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' }))
    await page.goto('/notifications', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('notification-item')).toContainText('Alex heeft je toegevoegd aan de reis “Rome weekend” in Beach house.')
  })
})
