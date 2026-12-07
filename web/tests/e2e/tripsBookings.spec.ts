import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie } from './mockFeed'
import { linkPacking, mockTripsApi, newTripsMock, seedTrip } from './mockTrips'
import type { SeedTrip, TripsMock } from './mockTrips'
import { mockListsApi, newListsMock } from './mockLists'
import type { ListsMock } from './mockLists'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  path: string
  seed?: (mock: TripsMock, lists: ListsMock, packing: ReturnType<typeof linkPacking>) => void
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options): Promise<{ mock: TripsMock, lists: ListsMock }> {
  const mock = newTripsMock('Member')
  const lists = newListsMock('Member')
  const packing = linkPacking(mock, lists)
  options.seed?.(mock, lists, packing)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'events', 'calendar', 'trips', 'lists'])])
  await mockListsApi(page, lists)
  await mockTripsApi(page, mock)
  await page.goto(options.path, { waitUntil: 'networkidle' })
  return { mock, lists }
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
  startDate: '2026-08-01',
  endDate: '2026-08-03',
  budgetCents: 100_000,
  participants: [me, alex.userId],
  createdBy: me,
  bookings: [
    { id: 'b1', kind: 'Hotel', title: 'Hotel Colosseo', provider: 'Booking.com', confirmationCode: 'ABC123XY', costCents: 30_000, paidBy: me, status: 'Booked', startsAt: '2026-08-01T13:00:00Z', endsAt: '2026-08-03T09:00:00Z', url: 'https://hotel.example.test/res' },
    { id: 'b2', kind: 'Flight', title: 'Brussels to Rome', costCents: 12_000, paidBy: alex.userId, status: 'Idea' },
    { id: 'b3', kind: 'Car', title: 'Rental car', costCents: 50_000, status: 'Cancelled' },
  ],
}

test.describe('bookings', () => {
  const path = '/spaces/s1/trips/t1?tab=bookings'
  const booking = (page: Page, title: string) => page.getByTestId('booking').filter({ hasText: title })

  test('lists bookings with kind, status, cost and payer', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome) } })
    await expect(page.getByTestId('section-bookings')).toHaveAttribute('aria-current', 'page')
    await expect(page.getByTestId('booking')).toHaveCount(3)
    const hotel = booking(page, 'Hotel Colosseo')
    await expect(hotel).toContainText('Hotel')
    await expect(hotel.getByTestId('booking-status')).toHaveText('Booked')
    await expect(hotel.getByTestId('booking-cost-text')).toContainText('300')
    await expect(hotel.getByTestId('booking-cost-text')).toContainText('paid by You')
    await expect(hotel).toContainText('Booking.com')
    await expect(hotel.getByRole('link', { name: /hotel.example.test/ })).toHaveAttribute('href', 'https://hotel.example.test/res')
    await expect(booking(page, 'Brussels to Rome').getByTestId('booking-status')).toHaveText('Idea')
    await expect(booking(page, 'Rental car').getByTestId('booking-status')).toHaveText('Cancelled')
  })

  test('hides the confirmation code until you reveal it', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome) } })
    const hotel = booking(page, 'Hotel Colosseo')
    await expect(hotel.getByTestId('booking-code-value')).toHaveText('••••XY')
    const reveal = hotel.getByTestId('reveal-code')
    await expect(reveal).toHaveAttribute('aria-pressed', 'false')
    await reveal.click()
    await expect(hotel.getByTestId('booking-code-value')).toHaveText('ABC123XY')
    await expect(reveal).toHaveAttribute('aria-pressed', 'true')
    await reveal.click()
    await expect(hotel.getByTestId('booking-code-value')).toHaveText('••••XY')
  })

  test('never shows codes to people who are not on the trip', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, { ...rome, participants: [alex.userId], createdBy: alex.userId }) } })
    await expect(page.getByTestId('booking-code-row')).toHaveCount(0)
    await expect(page.getByTestId('code-hidden-note').first()).toContainText('only visible to people on this trip')
    await expect(page.getByTestId('bookings-readonly')).toBeVisible()
    await expect(page.getByTestId('add-booking')).toHaveCount(0)
    await expect(page.getByTestId('edit-booking')).toHaveCount(0)
  })

  test('validates and adds a booking, converting local times to UTC and the cost to cents', async ({ page }) => {
    const { mock } = await open(page, { path, seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByTestId('add-booking').click()
    await expect(page.getByTestId('booking-title')).toBeFocused()
    await page.getByTestId('save-booking').click()
    await expect(page.getByTestId('error-title')).toContainText('Give the booking a title')
    await page.getByTestId('booking-title').fill('Colosseum tickets')
    await page.getByTestId('booking-kind-Activity').click()
    await page.getByTestId('booking-start').fill('2026-08-02T09:00')
    await page.getByTestId('booking-end').fill('2026-08-02T08:00')
    await page.getByTestId('save-booking').click()
    await expect(page.getByTestId('error-end')).toContainText('cannot be before')
    await page.getByTestId('booking-end').fill('2026-08-02T11:00')
    await page.getByTestId('booking-cost').fill('45.50')
    await page.getByTestId('booking-code').fill('TKT-9')
    await page.getByTestId('booking-paid-by').selectOption(alex.userId)
    await page.getByTestId('booking-status-select').selectOption('Booked')
    await page.getByTestId('save-booking').click()
    await expect(booking(page, 'Colosseum tickets')).toBeVisible()
    await expect(page.getByTestId('live-status')).toHaveText('Colosseum tickets added.')
    expect(lastCall(mock, 'POST', /bookings$/)!.body).toMatchObject({
      kind: 'Activity', title: 'Colosseum tickets', startsAt: '2026-08-02T07:00:00.000Z', endsAt: '2026-08-02T09:00:00.000Z', costCents: 4550,
      confirmationCode: 'TKT-9', paidByUserId: alex.userId, status: 'Booked', currency: 'EUR',
    })
  })

  test('shows server errors next to the field', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome); mock.forceError = { match: /^POST trips\/t1\/bookings$/, status: 400, code: 'validation_failed', errors: { CostCents: ['Too expensive.'] } } } })
    await page.getByTestId('add-booking').click()
    await page.getByTestId('booking-title').fill('Yacht')
    await page.getByTestId('booking-cost').fill('999')
    await page.getByTestId('save-booking').click()
    await expect(page.getByTestId('error-cost')).toHaveText('Too expensive.')
  })

  test('edits and deletes a booking', async ({ page }) => {
    const { mock } = await open(page, { path, seed: (seed) => { seedTrip(seed, rome) } })
    await page.getByRole('button', { name: 'Edit Brussels to Rome' }).click()
    await expect(page.getByTestId('booking-title')).toHaveValue('Brussels to Rome')
    await page.getByTestId('booking-title').fill('Brussels to Fiumicino')
    await page.getByTestId('booking-status-select').selectOption('Booked')
    await page.getByTestId('save-booking').click()
    await expect(booking(page, 'Brussels to Fiumicino').getByTestId('booking-status')).toHaveText('Booked')
    expect(lastCall(mock, 'PUT', /bookings\/b2$/)!.body).toMatchObject({ title: 'Brussels to Fiumicino', status: 'Booked', costCents: 12000 })
    await page.getByRole('button', { name: 'Delete Rental car' }).click()
    await page.getByRole('button', { name: 'Confirm deleting Rental car' }).click()
    await expect(page.getByTestId('booking')).toHaveCount(2)
    expect(lastCall(mock, 'DELETE', /bookings\/b3$/)).toBeTruthy()
  })

  test('shares a booking as an expense once', async ({ page }) => {
    const { mock } = await open(page, { path, seed: (seed) => { seedTrip(seed, rome) } })
    const hotel = booking(page, 'Hotel Colosseo')
    await hotel.getByTestId('share-booking').click()
    await expect(hotel.getByTestId('share-confirm-text')).toContainText('split evenly between 2 participants')
    await hotel.getByTestId('confirm-share').click()
    await expect(hotel.getByTestId('booking-shared')).toHaveText('Shared as expense')
    await expect(hotel.getByTestId('share-booking')).toHaveCount(0)
    await expect(hotel.getByTestId('open-expense')).toHaveAttribute('href', '/spaces/s1/expenses')
    expect(lastCall(mock, 'POST', /share-expense$/)!.path).toBe('trips/t1/bookings/b1/share-expense')
    await expect(page.getByTestId('live-status')).toHaveText('Hotel Colosseo shared as an expense.')
  })

  test('explains when a booking was already shared', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome); mock.forceError = { match: /share-expense$/, status: 409, code: 'already_shared' } } })
    const hotel = booking(page, 'Hotel Colosseo')
    await hotel.getByTestId('share-booking').click()
    await hotel.getByTestId('confirm-share').click()
    await expect(page.getByTestId('bookings-error')).toContainText('already been shared')
  })

  test('has an empty state and fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path, seed: (mock) => { seedTrip(mock, { ...rome, bookings: [] }) } })
    await expect(page.getByTestId('bookings-empty')).toContainText('No bookings yet')
    await noOverflow(page)
    await tapTargetsOk(page)
  })

  test('fits a 375px screen with bookings and the form open', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome) } })
    await noOverflow(page)
    await tapTargetsOk(page)
    await page.getByTestId('add-booking').click()
    await noOverflow(page)
    await tapTargetsOk(page)
    const sizes = await page.locator('main input, main select, main textarea').evaluateAll((nodes) => nodes.map((node) => parseFloat(getComputedStyle(node).fontSize)))
    expect(Math.min(...sizes)).toBeGreaterThanOrEqual(16)
  })

  test('renders in Dutch', async ({ page }) => {
    await open(page, { path, locale: 'nl', seed: (mock) => { seedTrip(mock, rome) } })
    await expect(page.getByRole('heading', { level: 3, name: 'Boekingen' })).toBeVisible()
    await expect(booking(page, 'Hotel Colosseo').getByTestId('reveal-code')).toHaveText('Code tonen')
    await expect(booking(page, 'Hotel Colosseo').getByTestId('booking-status')).toHaveText('Geboekt')
  })
})

test.describe('budget', () => {
  const path = '/spaces/s1/trips/t1?tab=budget'

  test('shows progress against the budget with text, by type and by person', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome) } })
    const meter = page.getByTestId('budget-meter')
    await expect(meter).toHaveAttribute('role', 'progressbar')
    await expect(meter).toHaveAttribute('aria-valuenow', '42')
    await expect(page.getByTestId('budget-summary')).toContainText('420')
    await expect(page.getByTestId('budget-summary')).toContainText('(42%)')
    await expect(page.getByTestId('budget-remaining')).toContainText('580')
    await expect(page.getByTestId('budget-kind-row')).toHaveCount(2)
    await expect(page.getByTestId('budget-by-kind')).toContainText('Hotel')
    await expect(page.getByTestId('budget-by-kind')).not.toContainText('Car')
    await expect(page.getByTestId('budget-person-row')).toHaveCount(2)
    await expect(page.getByTestId('budget-by-person')).toContainText('You')
    await expect(page.getByTestId('budget-by-person')).toContainText('Alex')
  })

  test('warns in words when over budget', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, { ...rome, budgetCents: 30_000 }) } })
    await expect(page.getByTestId('budget-remaining')).toContainText('Over budget by')
    await expect(page.getByTestId('budget-remaining')).toContainText('120')
    await expect(page.getByTestId('budget-meter')).toHaveAttribute('aria-valuenow', '100')
  })

  test('works without a budget and without spending', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, { ...rome, budgetCents: null, bookings: [] }) } })
    await expect(page.getByTestId('budget-meter')).toHaveCount(0)
    await expect(page.getByTestId('budget-summary')).toContainText('spent so far')
    await expect(page.getByTestId('budget-empty')).toContainText('Nothing spent yet')
  })

  test('has an error state with retry', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome); mock.failNextBudget = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load the budget')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('budget-summary')).toBeVisible()
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path, seed: (mock) => { seedTrip(mock, rome) } })
    await expect(page.getByTestId('budget-meter')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('packing', () => {
  const path = '/spaces/s1/trips/t1?tab=packing'
  const trip: SeedTrip = { id: 't1', name: 'Rome weekend', startDate: '2026-08-01', endDate: '2026-08-03', participants: [me], createdBy: me }

  test('shows an empty state with the creation forms', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, trip) } })
    await expect(page.getByTestId('packing-empty')).toContainText('No packing lists yet')
    await expect(page.getByTestId('packing-form')).toBeVisible()
    await expect(page.getByTestId('template-form')).toBeVisible()
  })

  test('creates a list and reuses the checklist to tick items off', async ({ page }) => {
    const { mock, lists } = await open(page, { path, seed: (seed) => { seedTrip(seed, trip) } })
    await page.getByTestId('create-packing').click()
    await expect(page.getByTestId('error-packing-title')).toContainText('Give the list a title')
    await page.getByTestId('packing-title').fill('Hand luggage')
    await page.getByTestId('create-packing').click()
    await expect(page.getByTestId('list-title')).toHaveText('Hand luggage')
    expect(lastCall(mock, 'POST', /packing$/)!.body).toEqual({ title: 'Hand luggage' })
    await page.getByTestId('new-item-text').fill('Passport')
    await page.getByTestId('add-item').click()
    await expect(page.getByTestId('list-item')).toHaveCount(1)
    await page.getByTestId('item-toggle').click()
    await expect(page.getByTestId('item-toggle')).toHaveAttribute('aria-checked', 'true')
    await expect(page.getByTestId('packing-lists')).toContainText('Hand luggage (1/1)')
    expect(lists.lists[0]!.items[0]!.done).toBe(true)
    await expect(page.getByRole('link', { name: /Back to lists/ })).toHaveCount(0)
  })

  test('creates a prefilled list from a template', async ({ page }) => {
    const { mock } = await open(page, { path, seed: (seed) => { seedTrip(seed, trip) } })
    await page.getByTestId('packing-template').selectOption('beach')
    await page.getByTestId('create-from-template').click()
    await expect(page.getByTestId('list-item')).toHaveCount(3)
    await expect(page.getByTestId('item-text').first()).toHaveText('Sunscreen')
    expect(lastCall(mock, 'POST', /from-template$/)!.body).toEqual({ template: 'beach' })
    await expect(page.getByTestId('live-status').first()).toContainText('created')
  })

  test('switches between lists and deletes one', async ({ page }) => {
    await open(page, {
      path,
      seed: (mock) => {
        seedTrip(mock, trip)
        mock.packing!.create('t1', 'Clothes', ['Socks'])
        mock.packing!.create('t1', 'Toiletries', ['Toothbrush', 'Soap'])
      },
    })
    await expect(page.getByTestId('list-title')).toHaveText('Clothes')
    await expect(page.getByTestId('packing-lists')).toContainText('Toiletries (0/2)')
    await page.getByRole('button', { name: /Toiletries/ }).click()
    await expect(page.getByTestId('list-title')).toHaveText('Toiletries')
    await expect(page.getByRole('button', { name: /Toiletries/ })).toHaveAttribute('aria-pressed', 'true')
    await page.getByTestId('delete-list').click()
    await page.getByTestId('confirm-delete-list').click()
    await expect(page.getByTestId('list-title')).toHaveText('Clothes')
    await expect(page).toHaveURL(/tab=packing/)
  })

  test('is read-only for people who did not join', async ({ page }) => {
    await open(page, { path, seed: (mock) => { seedTrip(mock, { ...trip, participants: [alex.userId], createdBy: alex.userId }) } })
    await expect(page.getByTestId('packing-readonly')).toBeVisible()
    await expect(page.getByTestId('packing-form')).toHaveCount(0)
  })

  test('shows packed counts on the overview', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/trips/t1',
      seed: (mock) => {
        seedTrip(mock, trip)
        mock.packing!.create('t1', 'Clothes', ['Socks', 'Shirt'])
      },
    })
    await expect(page.getByTestId('trip-stats')).toContainText('0/2 packed')
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path, seed: (mock) => { seedTrip(mock, trip); mock.packing!.create('t1', 'Clothes', ['Socks']) } })
    await expect(page.getByTestId('list-title')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})
