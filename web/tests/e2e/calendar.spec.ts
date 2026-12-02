import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie } from './mockFeed'
import { calendarNow, mockCalendarApi, newCalendarMock } from './mockCalendar'
import type { CalendarMock } from './mockCalendar'
import { makeNotification, mockNotifications } from './mockNotifications'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  path?: string
  seed?: (mock: CalendarMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
  spaceType?: string
  twoSpaces?: boolean
}

function seedStandard(mock: CalendarMock) {
  mock.items.push(
    { type: 'event', id: 'ev1', spaceId: 's1', title: 'BBQ', start: '2026-07-17T16:00:00Z', end: '2026-07-17T19:00:00Z', myRsvp: 'Going' },
    { type: 'birthday', id: 'b1', spaceId: 's1', title: 'Alex', start: '2026-07-20', turning: 30, userId: alex.userId },
    { type: 'important_date', id: 'd1', spaceId: 's1', title: 'Anniversary dinner', start: '2026-07-25', kind: 'Anniversary' },
    { type: 'event', id: 'ev2', spaceId: 's1', title: 'August picnic', start: '2026-08-05T10:00:00Z', end: null },
  )
}

async function open(page: Page, options: Options = {}): Promise<CalendarMock> {
  const role = options.role ?? 'Member'
  const mock = newCalendarMock(role)
  mock.spaceType = options.spaceType ?? 'Friends'
  options.seed?.(mock)
  await page.clock.setFixedTime(calendarNow)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  const space = makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'calendar'])
  space.type = mock.spaceType
  const spaces = [space]
  if (options.twoSpaces) spaces.push(makeSpace('s2', 'Ski trip', 'Member', ['calendar']))
  await mockSpacesApi(page, spaces)
  await mockCalendarApi(page, mock)
  await page.goto(options.path ?? '/calendar', { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main summary, main input:not([type=checkbox]):not([type=hidden]), main textarea, dialog[open] button, dialog[open] select, dialog[open] input:not([type=checkbox])'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
      .map((element) => ({ text: (element.textContent ?? element.getAttribute('aria-label') ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

const day = (page: Page, key: string) => page.locator(`[data-day="${key}"]`)
const calendarCalls = (mock: CalendarMock) => mock.calls.filter((call) => call.path.endsWith('calendar'))

test.describe('calendar page', () => {
  test('shows events, birthdays and dates in the month grid and the day panel', async ({ page }) => {
    await open(page, { seed: seedStandard })
    await expect(page.getByRole('heading', { level: 1, name: 'Calendar' })).toBeVisible()
    await expect(page.getByTestId('calendar-heading')).toHaveText('July 2026')
    await expect(page.getByTestId('calendar-summary')).toHaveText('3 items this month')
    await expect(day(page, '2026-07-17')).toHaveAttribute('data-count', '1')
    await expect(day(page, '2026-07-20')).toHaveAttribute('data-count', '1')
    await expect(day(page, '2026-07-25')).toHaveAttribute('data-count', '1')
    await expect(day(page, '2026-07-18')).toHaveAttribute('data-count', '0')

    await day(page, '2026-07-17').click()
    const item = page.getByTestId('calendar-item')
    await expect(item).toHaveCount(1)
    await expect(item).toContainText('Event')
    await expect(item).toContainText('BBQ')
    await expect(item).toContainText('Going')
    await expect(item).toContainText('18:00')

    await day(page, '2026-07-20').click()
    await expect(page.getByTestId('calendar-item')).toContainText('Birthday')
    await expect(page.getByTestId('calendar-item')).toContainText('Alex')
    await expect(page.getByTestId('calendar-item')).toContainText('turns 30')

    await day(page, '2026-07-25').click()
    await expect(page.getByTestId('calendar-item')).toContainText('Important date')
    await expect(page.getByTestId('calendar-item')).toContainText('Anniversary')
  })

  test('marks item types with an icon in the grid, not only by colour', async ({ page }) => {
    await open(page, { seed: seedStandard })
    const chip = day(page, '2026-07-20').getByTestId('day-chip')
    await expect(chip).toHaveAttribute('data-type', 'birthday')
    await expect(chip.locator('svg')).toHaveCount(1)
    await expect(day(page, '2026-07-20')).toHaveAttribute('aria-label', /1 item/)
  })

  test('switches to the agenda and links items to their pages', async ({ page }) => {
    await open(page, { seed: seedStandard })
    await page.getByTestId('view-agenda').click()
    await expect(page.getByTestId('view-agenda')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('agenda-day')).toHaveCount(3)
    await expect(page.getByTestId('calendar-item').first()).toHaveAttribute('href', '/spaces/s1/events/ev1')
    await expect(page.getByTestId('calendar-item').nth(1)).toHaveAttribute('href', '/spaces/s1/members')
    await expect(page.getByTestId('calendar-item').nth(2)).toHaveAttribute('href', '/spaces/s1/dates')
    await page.getByTestId('calendar-item').first().click()
    await expect(page).toHaveURL(/\/spaces\/s1\/events\/ev1$/)
  })

  test('filters by type and by space', async ({ page }) => {
    await open(page, {
      twoSpaces: true,
      seed: (mock) => {
        seedStandard(mock)
        mock.items.push({ type: 'important_date', id: 'd9', spaceId: 's2', spaceName: 'Ski trip', title: 'Ski day', start: '2026-07-22', kind: 'Custom' })
      },
    })
    await expect(page.getByTestId('calendar-summary')).toHaveText('4 items this month')
    await page.getByTestId('filter-birthday').click()
    await expect(page.getByTestId('filter-birthday')).toHaveAttribute('aria-pressed', 'false')
    await expect(day(page, '2026-07-20')).toHaveAttribute('data-count', '0')
    await expect(page.getByTestId('calendar-summary')).toHaveText('3 items this month')

    await page.getByTestId('filter-space').selectOption('s2')
    await expect(page.getByTestId('calendar-summary')).toHaveText('1 item this month')
    await day(page, '2026-07-22').click()
    await expect(page.getByTestId('calendar-item')).toContainText('Ski trip')

    await day(page, '2026-07-17').click()
    await expect(page.getByTestId('calendar-day')).toContainText('Nothing on this day matches your filters.')
    await page.getByTestId('clear-filters').click()
    await expect(page.getByTestId('calendar-summary')).toHaveText('4 items this month')
  })

  test('navigates months, asks for a bounded range and jumps back to today', async ({ page }) => {
    const mock = await open(page, { seed: seedStandard })
    await page.getByTestId('calendar-next').click()
    await expect(page.getByTestId('calendar-heading')).toHaveText('August 2026')
    await expect(day(page, '2026-08-05')).toHaveAttribute('data-count', '1')
    const last = calendarCalls(mock).at(-1)!
    expect(last.path).toBe('me/calendar')
    expect(last.query).toBe('?from=2026-07-26&to=2026-09-07')
    await page.getByTestId('calendar-prev').click()
    await page.getByTestId('calendar-prev').click()
    await expect(page.getByTestId('calendar-heading')).toHaveText('June 2026')
    await page.getByTestId('calendar-today').click()
    await expect(page.getByTestId('calendar-heading')).toHaveText('July 2026')
    await expect(day(page, '2026-07-15')).toBeFocused()
    for (const call of calendarCalls(mock)) {
      const params = new URLSearchParams(call.query)
      const span = (Date.parse(params.get('to')!) - Date.parse(params.get('from')!)) / 86_400_000
      expect(span).toBeLessThanOrEqual(93)
    }
  })

  test('supports arrow keys, Home, End and Page keys on the grid', async ({ page }) => {
    await open(page, { seed: seedStandard })
    await day(page, '2026-07-15').focus()
    await page.keyboard.press('ArrowRight')
    await expect(day(page, '2026-07-16')).toBeFocused()
    await page.keyboard.press('ArrowDown')
    await expect(day(page, '2026-07-23')).toBeFocused()
    await page.keyboard.press('Home')
    await expect(day(page, '2026-07-20')).toBeFocused()
    await expect(page.getByTestId('calendar-day')).toContainText('Alex')
    await page.keyboard.press('PageDown')
    await expect(page.getByTestId('calendar-heading')).toHaveText('August 2026')
    await expect(day(page, '2026-08-20')).toBeFocused()
  })

  test('shows an error with retry', async ({ page }) => {
    const mock = await open(page, { seed: (m) => { seedStandard(m); m.failNextCalendar = 2 } })
    await expect(page.getByTestId('calendar-error')).toContainText('Could not load the calendar.')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('calendar-error')).toHaveCount(0)
    await expect(day(page, '2026-07-17')).toHaveAttribute('data-count', '1')
    expect(calendarCalls(mock)).toHaveLength(3)
  })

  test('shows empty states for the day and the agenda', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('calendar-summary')).toHaveText('Nothing this month')
    await expect(page.getByTestId('calendar-day')).toContainText('Nothing planned on this day.')
    await page.getByTestId('view-agenda').click()
    await expect(page.getByTestId('agenda-empty')).toContainText('Nothing this month')
  })

  test('fits a 375px screen with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { seed: seedStandard })
    await noOverflow(page)
    await tapTargetsOk(page)
    await page.getByTestId('view-agenda').click()
    await noOverflow(page)
    await tapTargetsOk(page)
  })

  test('is reachable from the main navigation', async ({ page }) => {
    await open(page, { path: '/' })
    const mobile = (page.viewportSize()?.width ?? 1280) < 768
    if (mobile) {
      await page.getByTestId('more-button').click()
      await page.getByRole('dialog', { name: 'More' }).getByRole('link', { name: 'Calendar' }).click()
    }
    else {
      await page.getByRole('navigation', { name: 'Main navigation' }).first().getByRole('link', { name: 'Calendar' }).click()
    }
    await expect(page).toHaveURL(/\/calendar$/)
  })

  test('renders in Dutch', async ({ page }) => {
    await open(page, { locale: 'nl', seed: seedStandard })
    await expect(page.getByTestId('calendar-heading')).toHaveText('juli 2026')
    await expect(page.getByTestId('filter-event')).toContainText('Evenementen')
    await expect(page.getByTestId('calendar-summary')).toHaveText('3 items deze maand')
    await day(page, '2026-07-20').click()
    await expect(page.getByTestId('calendar-item')).toContainText('Verjaardag')
    await expect(page.getByTestId('calendar-item')).toContainText('wordt 30')
  })
})

test.describe('space calendar', () => {
  test('only shows the items of that space', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/calendar',
      seed: (m) => {
        seedStandard(m)
        m.items.push({ type: 'important_date', id: 'd9', spaceId: 's2', title: 'Elsewhere', start: '2026-07-22', kind: 'Custom' })
      },
    })
    await expect(page.getByTestId('calendar-summary')).toHaveText('3 items this month')
    expect(calendarCalls(mock).at(-1)!.path).toBe('spaces/s1/calendar')
    await expect(page.getByTestId('filter-space')).toHaveCount(0)
    await page.getByTestId('to-dates').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/dates$/)
  })

  test('explains when the module is switched off', async ({ page }) => {
    await open(page, { path: '/spaces/s1/calendar', modules: ['feed'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('shows upcoming birthdays and dates on the space home', async ({ page }) => {
    await open(page, { path: '/spaces/s1', seed: seedStandard, modules: ['calendar'] })
    const strip = page.getByTestId('birthday-strip')
    await expect(strip.getByTestId('strip-item')).toHaveCount(2)
    await expect(strip.getByTestId('strip-item').first()).toContainText('Alex')
    await expect(strip.getByTestId('strip-item').first()).toContainText('Birthday')
    await expect(strip.getByTestId('strip-item').first()).toContainText('turns 30')
    await expect(strip.getByTestId('strip-item').nth(1)).toContainText('Anniversary dinner')
    await strip.getByTestId('see-all-dates').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/dates$/)
  })

  test('shows an empty strip', async ({ page }) => {
    await open(page, { path: '/spaces/s1', modules: ['calendar'] })
    await expect(page.getByTestId('strip-empty')).toContainText('No birthdays or important dates')
  })

  test('links to the important dates from the space tiles', async ({ page }) => {
    await open(page, { path: '/spaces/s1', modules: ['calendar'] })
    await page.getByTestId('dates-tile').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/dates$/)
  })
})

test.describe('important dates', () => {
  const mine = { id: 'mine', spaceId: 's1', title: 'Our trip', date: '2020-02-29', kind: 'Milestone', repeatsYearly: true, remindDaysBefore: 1, notes: 'Lisbon', createdBy: jamie.userId }
  const theirs = { id: 'theirs', spaceId: 's1', title: 'Alex moved in', date: '2019-09-01', kind: 'Custom', repeatsYearly: false, remindDaysBefore: 0, notes: null, createdBy: alex.userId }

  test('lists dates with next occurrence and only lets the owner manage their own', async ({ page }) => {
    await open(page, { path: '/spaces/s1/dates', seed: (m) => m.dates.push({ ...mine }, { ...theirs }) })
    await expect(page.getByTestId('date-card')).toHaveCount(2)
    const first = page.getByTestId('date-card').first()
    await expect(first).toContainText('Our trip')
    await expect(first.getByTestId('date-next')).toHaveText(/Next: 28 February 2027, in 228 days/)
    await expect(first).toContainText('Repeats every year')
    await expect(first).toContainText('Lisbon')
    await expect(first.getByTestId('edit-date')).toBeVisible()
    const second = page.getByTestId('date-card').nth(1)
    await expect(second.getByTestId('date-next')).toHaveText('1 September 2019')
    await expect(second.getByTestId('edit-date')).toHaveCount(0)
    await expect(second.getByTestId('delete-date')).toHaveCount(0)
  })

  test('admins can manage dates of others', async ({ page }) => {
    await open(page, { path: '/spaces/s1/dates', role: 'Admin', seed: (m) => m.dates.push({ ...theirs }) })
    await expect(page.getByTestId('edit-date')).toBeVisible()
    await expect(page.getByTestId('delete-date')).toBeVisible()
  })

  test('shows empty and error states', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/dates', seed: (m) => { m.failNextDatesList = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load the important dates.')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('dates-empty')).toContainText('No important dates yet')
    expect(mock.calls.filter((call) => call.method === 'GET')).toHaveLength(3)
  })

  test('validates, creates and announces a new date', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/dates' })
    await page.getByTestId('add-date').click()
    await page.getByTestId('submit-date').click()
    await expect(page.getByTestId('error-title')).toHaveText('Enter a title.')
    await expect(page.getByTestId('error-date')).toHaveText('Pick a date.')
    await expect(page.locator('#date-title')).toBeFocused()
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)

    await page.locator('#date-title').fill('  Grandma 80th ')
    await page.locator('#date-date').fill('2026-09-03')
    await page.locator('#date-kind').selectOption('Milestone')
    await page.locator('#date-remind').selectOption('7')
    await page.getByTestId('submit-date').click()
    await expect(page.getByTestId('date-form')).toBeHidden()
    expect(mock.calls.find((call) => call.method === 'POST')!.body).toEqual({
      title: 'Grandma 80th',
      date: '2026-09-03',
      kind: 'Milestone',
      repeatsYearly: true,
      remindDaysBefore: 7,
      notes: null,
    })
    await expect(page.getByTestId('date-card')).toHaveCount(1)
    await expect(page.getByTestId('date-next')).toHaveText(/Next: 3 September 2026, in 50 days/)
    await expect(page.getByTestId('date-status')).toHaveText('Date added.')
  })

  test('shows server validation and failures inside the form', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/dates' })
    mock.forceDateError = { status: 400, code: 'validation_failed', errors: { Title: ['Server says no'] } }
    await page.getByTestId('add-date').click()
    await page.locator('#date-title').fill('Something')
    await page.locator('#date-date').fill('2026-09-03')
    await page.getByTestId('submit-date').click()
    await expect(page.getByTestId('error-title')).toHaveText('Server says no')
    mock.forceDateError = { status: 500 }
    await page.getByTestId('submit-date').click()
    await expect(page.getByTestId('form-error')).toHaveText('Something went wrong. Please try again.')
  })

  test('edits a date with the form prefilled', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/dates', seed: (m) => m.dates.push({ ...mine }) })
    await page.getByTestId('edit-date').click()
    await expect(page.locator('#date-title')).toHaveValue('Our trip')
    await expect(page.locator('#date-date')).toHaveValue('2020-02-29')
    await page.locator('#date-title').fill('Our Lisbon trip')
    await page.locator('#date-repeats').uncheck()
    await page.getByTestId('submit-date').click()
    await expect(page.getByTestId('date-form')).toBeHidden()
    expect(mock.calls.find((call) => call.method === 'PUT')!.body).toMatchObject({ title: 'Our Lisbon trip', repeatsYearly: false, notes: 'Lisbon' })
    await expect(page.getByTestId('date-title')).toHaveText('Our Lisbon trip')
    await expect(page.getByTestId('date-status')).toHaveText('Date saved.')
  })

  test('asks before deleting', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/dates', seed: (m) => m.dates.push({ ...mine }) })
    await page.getByTestId('delete-date').click()
    await expect(page.getByRole('dialog')).toContainText('Delete this date?')
    await page.getByTestId('cancel-delete').click()
    await expect(page.getByTestId('date-card')).toHaveCount(1)
    await page.getByTestId('delete-date').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page.getByTestId('dates-empty')).toBeVisible()
    expect(mock.calls.some((call) => call.method === 'DELETE' && call.path.endsWith('important-dates/mine'))).toBe(true)
    await expect(page.getByTestId('date-status')).toHaveText('Date deleted.')
  })

  test('uses couple wording in a couple space', async ({ page }) => {
    await open(page, { path: '/spaces/s1/dates', spaceType: 'Couple' })
    await expect(page.getByTestId('dates-empty')).toContainText('Add your anniversary, your first date')
    await page.getByTestId('add-date').click()
    await expect(page.locator('#date-kind')).toHaveValue('Anniversary')
    await expect(page.locator('#date-kind option').first()).toHaveText('Our anniversary')
  })

  test('fits a 375px screen with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: '/spaces/s1/dates', seed: (m) => m.dates.push({ ...mine }, { ...theirs }) })
    await noOverflow(page)
    await tapTargetsOk(page)
    await page.getByTestId('add-date').click()
    await noOverflow(page)
    await tapTargetsOk(page)
    const size = await page.locator('#date-title').evaluate((element) => Number.parseFloat(getComputedStyle(element).fontSize))
    expect(size).toBeGreaterThanOrEqual(16)
  })

  test('renders in Dutch', async ({ page }) => {
    await open(page, { path: '/spaces/s1/dates', locale: 'nl', seed: (m) => m.dates.push({ ...mine }) })
    await expect(page.getByRole('heading', { level: 2, name: 'Belangrijke data' })).toBeVisible()
    await expect(page.getByTestId('date-next')).toHaveText(/Volgende: 28 februari 2027, over 228 dagen/)
    await page.getByTestId('add-date').click()
    await page.getByTestId('submit-date').click()
    await expect(page.getByTestId('error-title')).toHaveText('Vul een titel in.')
  })
})

test.describe('profile calendar settings', () => {
  async function openProfile(page: Page, seed?: (mock: CalendarMock) => void) {
    const mock = newCalendarMock()
    seed?.(mock)
    await page.clock.setFixedTime(calendarNow)
    await mockSignedIn(page)
    await mockCalendarApi(page, mock)
    await page.goto('/profile', { waitUntil: 'networkidle' })
    return mock
  }

  test('shares the birthday by default and can switch it off', async ({ page }) => {
    await mockSignedIn(page)
    await mockCalendarApi(page, newCalendarMock())
    let body: Record<string, unknown> = {}
    await page.route('**/api/accounts/me', (route) => {
      if (route.request().method() === 'PUT') {
        body = route.request().postDataJSON()
        return route.fulfill({ json: { ...profile, shareBirthday: false } })
      }
      return route.fulfill({ json: profile })
    })
    await page.goto('/profile', { waitUntil: 'networkidle' })
    const toggle = page.getByTestId('share-birthday')
    await expect(toggle).toBeChecked()
    await expect(toggle).toHaveAccessibleName('Share my birthday')
    await toggle.setChecked(false, { force: true })
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible()
    expect(body.shareBirthday).toBe(false)
  })

  test('turns the feed on, copies, rotates after confirmation and turns off', async ({ page, context }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write']).catch(() => undefined)
    const mock = await openProfile(page)
    const card = page.getByTestId('calendar-feed')
    await expect(card.getByTestId('feed-off')).toBeVisible()
    await card.getByTestId('feed-enable').click()
    const url = card.getByTestId('feed-url')
    await expect(url).toHaveValue('https://framily.example.test/api/calendar/feed/token-1.ics')
    await expect(card.getByTestId('feed-notice')).toHaveText('Calendar feed is on.')
    await expect(card.getByTestId('feed-webcal')).toHaveAttribute('href', 'webcal://framily.example.test/api/calendar/feed/token-1.ics')

    await card.getByTestId('feed-copy').click()
    await expect(card.getByTestId('feed-notice')).toContainText(/Link copied|copy the selected link/)

    await card.getByTestId('feed-rotate').click()
    await expect(page.getByRole('dialog')).toContainText('the old one stops working')
    await page.getByTestId('feed-rotate-cancel').click()
    await expect(url).toHaveValue(/token-1/)
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(1)
    await card.getByTestId('feed-rotate').click()
    await page.getByTestId('feed-rotate-confirm').click()
    await expect(url).toHaveValue(/token-2/)
    await expect(card.getByTestId('feed-notice')).toContainText('The old one no longer works')

    await card.getByTestId('feed-revoke').click()
    await expect(card.getByTestId('feed-off')).toBeVisible()
    await expect(card.getByTestId('feed-notice')).toContainText('no longer works')
    expect(mock.calls.some((call) => call.method === 'DELETE' && call.path === 'me/calendar-feed')).toBe(true)
  })

  test('shows an existing feed and handles failures', async ({ page }) => {
    await openProfile(page, (mock) => { mock.feed = { url: 'https://framily.example.test/api/calendar/feed/abc.ics', enabled: true } })
    await expect(page.getByTestId('feed-url')).toHaveValue(/abc\.ics$/)
  })

  test('shows a retryable error when the feed cannot be loaded', async ({ page }) => {
    const mock = await openProfile(page, (m) => { m.failFeed = true })
    await expect(page.getByTestId('calendar-feed').getByRole('alert')).toContainText('Could not load your calendar feed.')
    mock.failFeed = false
    await page.getByTestId('calendar-feed').getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('feed-off')).toBeVisible()
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await openProfile(page, (mock) => { mock.feed = { url: 'https://framily.example.test/api/calendar/feed/' + 'a'.repeat(43) + '.ics', enabled: true } })
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('calendar notifications', () => {
  async function openNotifications(page: Page, locale?: 'nl') {
    await mockSignedIn(page)
    if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
    await mockNotifications(page, [
      makeNotification({ id: 'n-birthday', type: 'birthday.upcoming', spaceId: 's1', spaceName: 'Beach house', payload: { spaceId: 's1', spaceName: 'Beach house', name: 'Alex', daysBefore: 1, date: '2026-07-16', turning: 30 } }),
      makeNotification({ id: 'n-date', type: 'date.upcoming', spaceId: 's1', spaceName: 'Beach house', payload: { spaceId: 's1', spaceName: 'Beach house', title: 'Anniversary dinner', daysBefore: 0, date: '2026-07-15' } }),
    ])
    await page.route('**/api/spaces/**', (route) => route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' }))
    await page.goto('/notifications', { waitUntil: 'networkidle' })
  }

  test('renders reminders in English and links to the space', async ({ page }) => {
    await openNotifications(page)
    const items = page.getByTestId('notification-item')
    await expect(items.nth(0)).toContainText('Alex turns 30 tomorrow in Beach house.')
    await expect(items.nth(1)).toContainText('“Anniversary dinner” is today in Beach house.')
    await items.nth(1).locator('.notification__main').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/dates$/)
  })

  test('renders reminders in Dutch', async ({ page }) => {
    await openNotifications(page, 'nl')
    const items = page.getByTestId('notification-item')
    await expect(items.nth(0)).toContainText('Alex wordt morgen 30 in Beach house.')
    await expect(items.nth(1)).toContainText('“Anniversary dinner” is vandaag in Beach house.')
  })
})
