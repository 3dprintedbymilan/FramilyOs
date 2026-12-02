import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { calendarNow, mockCalendarApi, newCalendarMock } from './mockCalendar'
import type { CalendarMock } from './mockCalendar'
import { makeConnection, mockCalendarSyncApi, newCalendarSyncMock } from './mockCalendarSync'
import type { CalendarSyncMock } from './mockCalendarSync'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

const secret = 'abcd-efgh-ijkl-mnop'

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main summary, main input:not([type=checkbox]):not([type=radio]):not([type=hidden]), main textarea'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null)
      .map((element) => ({ text: (element.textContent ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

interface Options {
  path?: string
  locale?: 'en' | 'nl'
  seed?: (mock: CalendarSyncMock) => void
  available?: ('google' | 'microsoft')[]
}

async function openProfile(page: Page, options: Options = {}): Promise<CalendarSyncMock> {
  const sync = newCalendarSyncMock(options.available)
  options.seed?.(sync)
  await page.clock.setFixedTime(calendarNow)
  await mockSignedIn(page)
  if (options.locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  await mockCalendarApi(page, newCalendarMock())
  await mockCalendarSyncApi(page, sync)
  await page.route('**/__oauth/**', (route) => route.fulfill({ contentType: 'text/html', body: '<title>Provider</title><p>Provider sign-in</p>' }))
  await page.goto(options.path ?? '/profile', { waitUntil: 'networkidle' })
  return sync
}

const card = (page: Page) => page.getByTestId('calendar-sync')
const chooser = (page: Page) => page.getByTestId('sync-chooser')

async function addIcloud(page: Page) {
  await card(page).getByTestId('sync-connect-icloud').click()
  await card(page).getByTestId('icloud-apple-id').fill('sam@icloud.example')
  await card(page).getByTestId('icloud-app-password').fill(secret)
  await card(page).getByTestId('sync-form-submit').click()
}

test.describe('add an iCloud calendar', () => {
  test('explains the app-specific password and never echoes or keeps it', async ({ page }) => {
    const sync = await openProfile(page)
    await card(page).getByTestId('sync-connect-icloud').click()
    const form = card(page).getByTestId('sync-form-icloud')
    await expect(form.getByTestId('icloud-howto')).toContainText('app-specific password')
    await expect(form.getByTestId('icloud-link')).toHaveAttribute('href', 'https://appleid.apple.com')
    await expect(form.getByTestId('icloud-link')).toHaveAttribute('rel', /noopener/)
    const password = form.getByTestId('icloud-app-password')
    await expect(password).toHaveAttribute('type', 'password')
    await expect(password).toHaveAttribute('autocomplete', 'off')
    await expect(password).toHaveAccessibleName('App-specific password')

    await form.getByTestId('icloud-apple-id').fill('sam@icloud.example')
    await password.fill(secret)
    await form.getByTestId('sync-form-submit').click()

    await expect(chooser(page)).toBeVisible()
    const post = sync.calls.find((call) => call.method === 'POST' && call.path === '/api/calendar/connections/icloud')
    expect(post?.body).toEqual({ appleId: 'sam@icloud.example', appPassword: secret })
    await expect(card(page).getByTestId('sync-form-icloud')).toHaveCount(0)
    const stored = await page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }) + document.body.innerHTML)
    expect(stored).not.toContain(secret)
    expect(JSON.stringify(sync.calls.filter((call) => call.method !== 'POST'))).not.toContain(secret)
  })

  test('validates the fields before sending anything', async ({ page }) => {
    const sync = await openProfile(page)
    await card(page).getByTestId('sync-connect-icloud').click()
    await card(page).getByTestId('sync-form-submit').click()
    await expect(card(page).getByRole('alert').filter({ hasText: 'Enter your Apple ID.' })).toBeVisible()
    await expect(card(page).getByRole('alert').filter({ hasText: 'Enter the app-specific password.' })).toBeVisible()
    await expect(card(page).getByTestId('icloud-apple-id')).toHaveAttribute('aria-invalid', 'true')
    await card(page).getByTestId('icloud-apple-id').fill('not-an-email')
    await card(page).getByTestId('icloud-app-password').fill(secret)
    await card(page).getByTestId('sync-form-submit').click()
    await expect(card(page).getByRole('alert').filter({ hasText: 'as an email address' })).toBeVisible()
    expect(sync.calls.some((call) => call.method === 'POST')).toBe(false)
  })

  test('shows a clear error when Apple rejects the details and clears the password', async ({ page }) => {
    await openProfile(page, { seed: (mock) => { mock.rejectIcloud = true } })
    await addIcloud(page)
    await expect(card(page).getByTestId('sync-form-error')).toContainText('Apple did not accept these details')
    await expect(card(page).getByTestId('icloud-app-password')).toHaveValue('')
    await expect(card(page).getByTestId('sync-form-icloud')).toBeVisible()
  })

  test('shows a generic error when the server fails and can be cancelled', async ({ page }) => {
    const sync = await openProfile(page)
    sync.failNextAction = 1
    await addIcloud(page)
    await expect(card(page).getByTestId('sync-form-error')).toContainText('That did not work')
    await card(page).getByTestId('sync-form-cancel').click()
    await expect(card(page).getByTestId('sync-form-icloud')).toHaveCount(0)
  })

  test('re-entering a password is offered when iCloud needs attention', async ({ page }) => {
    await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('icloud', { status: 'needs_reauth' })) })
    await expect(card(page).getByTestId('sync-reauth-reason')).toContainText('Apple did not accept the app password')
    await card(page).getByTestId('sync-reconnect').click()
    await expect(card(page).getByTestId('sync-form-icloud')).toBeVisible()
  })
})

test.describe('add a calendar link', () => {
  test('converts webcal links, adds a read-only connection and skips the calendar chooser', async ({ page }) => {
    const sync = await openProfile(page)
    await card(page).getByTestId('sync-connect-ics').click()
    await card(page).getByTestId('ics-url').fill('webcal://club.example/matches.ics')
    await card(page).getByTestId('ics-name').fill('Club matches')
    await card(page).getByTestId('sync-form-submit').click()

    const post = sync.calls.find((call) => call.method === 'POST' && call.path === '/api/calendar/connections/ics')
    expect(post?.body).toEqual({ url: 'https://club.example/matches.ics', name: 'Club matches' })
    const connection = card(page).getByTestId('sync-ics')
    await expect(connection.getByTestId('sync-account')).toHaveText('Club matches')
    await expect(connection.getByTestId('sync-import')).toContainText('only for you')
    await expect(chooser(page)).toHaveCount(0)
    await expect(connection.getByTestId('sync-toggle-syncEvents')).toHaveCount(0)
    await expect(connection.getByTestId('sync-choose')).toHaveCount(0)
    await expect(card(page).getByTestId('sync-connect-ics')).toBeVisible()
  })

  test('rejects insecure and malformed links in the form', async ({ page }) => {
    const sync = await openProfile(page)
    await card(page).getByTestId('sync-connect-ics').click()
    await card(page).getByTestId('ics-url').fill('http://club.example/matches.ics')
    await card(page).getByTestId('sync-form-submit').click()
    await expect(card(page).getByRole('alert').filter({ hasText: 'must start with https://' })).toBeVisible()
    await expect(card(page).getByRole('alert').filter({ hasText: 'Give the calendar a name.' })).toBeVisible()
    await card(page).getByTestId('ics-url').fill('https://')
    await card(page).getByTestId('ics-name').fill('x')
    await card(page).getByTestId('sync-form-submit').click()
    await expect(card(page).getByRole('alert').filter({ hasText: 'not a valid link' })).toBeVisible()
    expect(sync.calls.some((call) => call.method === 'POST')).toBe(false)
  })

  test('explains when the server cannot use the link', async ({ page }) => {
    await openProfile(page, { seed: (mock) => { mock.rejectIcs = true } })
    await card(page).getByTestId('sync-connect-ics').click()
    await card(page).getByTestId('ics-url').fill('https://10.0.0.1/private.ics')
    await card(page).getByTestId('ics-name').fill('Nope')
    await card(page).getByTestId('sync-form-submit').click()
    await expect(card(page).getByTestId('sync-form-error')).toContainText('could not use that link')
  })
})

test.describe('choose calendars', () => {
  test('after connecting, picks an existing calendar with a plain-words warning and imports others', async ({ page }) => {
    const sync = await openProfile(page)
    await addIcloud(page)
    await expect(chooser(page).getByRole('heading', { name: 'Choose your calendars' })).toBeVisible()
    await expect(chooser(page).getByTestId('target-dedicated')).toBeChecked()
    await expect(chooser(page).getByTestId('chooser-target')).toContainText('Recommended')
    await expect(chooser(page).getByTestId('chooser-warning')).toHaveCount(0)
    await expect(chooser(page).getByTestId('target-cal-holidays')).toHaveCount(0)
    await expect(chooser(page).getByTestId('import-cal-holidays')).toBeVisible()
    await expect(chooser(page).getByRole('group', { name: 'Put Framily events in:' })).toBeVisible()
    await expect(chooser(page).getByRole('group', { name: 'Show events from:' })).toBeVisible()

    await chooser(page).getByTestId('target-cal-work').check()
    await expect(chooser(page).getByTestId('chooser-warning')).toHaveText('Framily will add and update its own events there. Your own events are never changed.')
    await chooser(page).getByTestId('import-cal-main').check()
    await chooser(page).getByTestId('import-cal-holidays').check()
    await chooser(page).getByTestId('chooser-save').click()

    const put = sync.calls.find((call) => call.method === 'PUT')
    expect(put?.path).toBe('/api/calendar/connections/c-icloud')
    expect(put?.body).toMatchObject({ targetCalendarId: 'cal-work', importCalendarIds: ['cal-main', 'cal-holidays'], importEvents: true })
    await expect(card(page).getByTestId('sync-notice')).toContainText('being moved')
    await expect(chooser(page)).toHaveCount(0)
    await expect(card(page).getByTestId('sync-target')).toHaveText('Framily events go in “Work”.')
    await expect(card(page).getByTestId('sync-import')).toHaveText('Showing events from 2 calendars.')
  })

  test('can be reopened later, keeps the saved choice and switches back to the dedicated calendar', async ({ page }) => {
    const sync = await openProfile(page, {
      seed: (mock) => mock.connections.push(makeConnection('google', { targetCalendarId: 'cal-work', targetCalendarName: 'Work', importCalendarIds: ['cal-holidays'], importEvents: true })),
    })
    await expect(card(page).getByTestId('sync-target')).toHaveText('Framily events go in “Work”.')
    await card(page).getByTestId('sync-choose').click()
    await expect(chooser(page).getByRole('heading', { name: 'Calendars' })).toBeVisible()
    await expect(chooser(page).getByTestId('target-cal-work')).toBeChecked()
    await expect(chooser(page).getByTestId('import-cal-holidays')).toBeChecked()
    await expect(chooser(page).getByTestId('chooser-warning')).toBeVisible()
    await chooser(page).getByTestId('target-dedicated').check()
    await chooser(page).getByTestId('import-cal-holidays').uncheck()
    await chooser(page).getByTestId('chooser-save').click()
    const put = sync.calls.filter((call) => call.method === 'PUT').at(-1)
    expect(put?.body).toMatchObject({ targetCalendarId: null, importCalendarIds: [], importEvents: false })
    await expect(card(page).getByTestId('sync-notice')).toHaveText('Saved. Your Framily events are being moved to the new calendar.')
    await expect(card(page).getByTestId('sync-target')).toContainText('separate “Framily” calendar')
  })

  test('cancel closes it without saving', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google')) })
    await card(page).getByTestId('sync-choose').click()
    await chooser(page).getByTestId('chooser-cancel').click()
    await expect(chooser(page)).toHaveCount(0)
    expect(sync.calls.some((call) => call.method === 'PUT')).toBe(false)
  })

  test('shows an error with retry when the calendars cannot be loaded', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => { mock.connections.push(makeConnection('microsoft')); mock.failCalendars = 2 } })
    await card(page).getByTestId('sync-choose').click()
    await expect(chooser(page).getByRole('alert')).toContainText('Could not load the calendars')
    await chooser(page).getByRole('button', { name: /retry|try again/i }).click()
    await expect(chooser(page).getByTestId('target-cal-main')).toBeVisible()
    expect(sync.calls.filter((call) => call.path.endsWith('/calendars'))).toHaveLength(3)
  })

  test('handles an account without calendars and a failing save', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => { mock.connections.push(makeConnection('google')); mock.accountCalendars = [] } })
    await card(page).getByTestId('sync-choose').click()
    await expect(chooser(page).getByTestId('chooser-empty')).toBeVisible()
    await expect(chooser(page).getByTestId('chooser-no-writable')).toBeVisible()
    sync.failNextAction = 1
    await chooser(page).getByTestId('chooser-save').click()
    await expect(chooser(page).getByTestId('chooser-error')).toContainText('That did not work')
    await expect(chooser(page)).toBeVisible()
  })

  test('opens by itself after returning from Google for a new connection', async ({ page }) => {
    await openProfile(page, { path: '/profile?calendar=connected', seed: (mock) => mock.connections.push(makeConnection('google', { lastSyncAt: null })) })
    await expect(chooser(page).getByRole('heading', { name: 'Choose your calendars' })).toBeVisible()
    await expect(card(page).getByTestId('sync-notice')).toContainText('connected')
    await chooser(page).getByTestId('chooser-skip').click()
    await expect(chooser(page)).toHaveCount(0)
  })

  test('is keyboard accessible', async ({ page }) => {
    await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google')) })
    await card(page).getByTestId('sync-choose').focus()
    await page.keyboard.press('Enter')
    await expect(chooser(page)).toBeVisible()
    await chooser(page).getByTestId('target-dedicated').focus()
    await page.keyboard.press('ArrowDown')
    await expect(chooser(page).getByTestId('target-cal-main')).toBeChecked()
    await expect(chooser(page).getByTestId('chooser-warning')).toBeVisible()
  })
})

test.describe('Dutch and small screens', () => {
  test('translates the iCloud form and the chooser', async ({ page }) => {
    await openProfile(page, { locale: 'nl' })
    await expect(card(page).getByTestId('sync-connect-icloud')).toHaveText('Apple iCloud koppelen')
    await expect(card(page).getByTestId('sync-connect-ics')).toHaveText('Agendalink toevoegen')
    await addIcloud(page)
    await expect(chooser(page).getByRole('group', { name: 'Zet Framily-afspraken in:' })).toBeVisible()
    await expect(chooser(page).getByTestId('chooser-target')).toContainText('Aanbevolen')
    await chooser(page).getByTestId('target-cal-work').check()
    await expect(chooser(page).getByTestId('chooser-warning')).toContainText('Je eigen afspraken worden nooit gewijzigd')
  })

  test('fits 375px with forms and the chooser open', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google', { accountEmail: 'a.very.long.address.for.testing@gmail.example' })) })
    await card(page).getByTestId('sync-connect-icloud').click()
    await noOverflow(page)
    await tapTargetsOk(page)
    const fontSizes = await card(page).locator('input[type=email], input[type=password]').evaluateAll((inputs) => inputs.map((input) => parseFloat(getComputedStyle(input).fontSize)))
    expect(Math.min(...fontSizes)).toBeGreaterThanOrEqual(16)
    await card(page).getByTestId('sync-form-cancel').click()
    await card(page).getByTestId('sync-connect-ics').click()
    await noOverflow(page)
    await tapTargetsOk(page)
    await card(page).getByTestId('sync-form-cancel').click()
    await card(page).getByTestId('sync-choose').click()
    await expect(chooser(page).getByTestId('target-cal-work')).toBeVisible()
    await chooser(page).getByTestId('target-cal-work').check()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

async function openCalendar(page: Page, options: { path?: string, locale?: 'nl', seed?: (mock: CalendarMock) => void } = {}): Promise<CalendarMock> {
  const mock = newCalendarMock()
  options.seed?.(mock)
  await page.clock.setFixedTime(calendarNow)
  await mockSignedIn(page)
  if (options.locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'events', 'calendar'])])
  await mockCalendarApi(page, mock)
  await page.goto(options.path ?? '/calendar', { waitUntil: 'networkidle' })
  return mock
}

function seedExternal(mock: CalendarMock) {
  mock.items.push(
    { type: 'event', id: 'ev1', spaceId: 's1', title: 'BBQ', start: '2026-07-17T16:00:00Z', end: '2026-07-17T19:00:00Z', myRsvp: 'Going' },
    { type: 'external', id: 'x1', spaceId: '', title: 'Dentist', start: '2026-07-17T07:00:00Z', end: '2026-07-17T08:00:00Z', calendarName: 'Sam Personal', location: 'Main Street 4' },
    { type: 'external', id: 'x2', spaceId: '', title: 'School holiday', start: '2026-07-20', end: '2026-07-22', allDay: true, calendarName: 'Holidays in Belgium' },
  )
}

const day = (page: Page, key: string) => page.locator(`[data-day="${key}"]`)

test.describe('private external items in the calendar', () => {
  test('shows them as muted private items without a link', async ({ page }) => {
    await openCalendar(page, { seed: seedExternal })
    await expect(day(page, '2026-07-17')).toHaveAttribute('data-count', '2')
    await day(page, '2026-07-17').click()
    const external = page.locator('[data-testid="calendar-item"][data-type="external"]')
    await expect(external).toHaveCount(1)
    await expect(external).toContainText('Private')
    await expect(external).toContainText('Dentist')
    await expect(external).toContainText('09:00')
    await expect(external).toContainText('Main Street 4')
    await expect(external.getByTestId('external-calendar')).toHaveText('From Sam Personal')
    await expect(external).toContainText('Only you can see this.')
    expect(await external.evaluate((element) => element.tagName)).toBe('DIV')
    await expect(page.locator('[data-testid="calendar-item"][data-type="event"]')).toHaveCount(1)
    await expect(page.locator('a[data-testid="calendar-item"][data-type="event"]')).toHaveCount(1)
  })

  test('spreads all-day items over their days, with an exclusive end', async ({ page }) => {
    await openCalendar(page, { seed: seedExternal })
    await expect(day(page, '2026-07-20')).toHaveAttribute('data-count', '1')
    await expect(day(page, '2026-07-21')).toHaveAttribute('data-count', '1')
    await expect(day(page, '2026-07-22')).toHaveAttribute('data-count', '0')
  })

  test('has a My calendars filter chip that hides them', async ({ page }) => {
    await openCalendar(page, { seed: seedExternal })
    const chip = page.getByTestId('filter-external')
    await expect(chip).toHaveText(/My calendars/)
    await expect(chip).toHaveAttribute('aria-pressed', 'true')
    await chip.focus()
    await page.keyboard.press('Enter')
    await expect(chip).toHaveAttribute('aria-pressed', 'false')
    await expect(day(page, '2026-07-17')).toHaveAttribute('data-count', '1')
    await expect(day(page, '2026-07-20')).toHaveAttribute('data-count', '0')
    await page.getByTestId('clear-filters').click()
    await expect(day(page, '2026-07-20')).toHaveAttribute('data-count', '1')
  })

  test('shows them in the agenda', async ({ page }) => {
    await openCalendar(page, { seed: seedExternal })
    await page.getByTestId('view-agenda').click()
    await expect(page.getByTestId('agenda-day')).toHaveCount(3)
    await expect(page.getByTestId('calendar-agenda').locator('[data-type="external"]')).toHaveCount(3)
  })

  test('are not part of a space calendar and have no filter there', async ({ page }) => {
    const mock = await openCalendar(page, { path: '/spaces/s1/calendar', seed: seedExternal })
    await expect(page.getByTestId('calendar-grid')).toBeVisible()
    await expect(page.getByTestId('filter-external')).toHaveCount(0)
    await expect(day(page, '2026-07-17')).toHaveAttribute('data-count', '1')
    expect(mock.calls.length).toBeGreaterThan(0)
  })

  test('is available in Dutch', async ({ page }) => {
    await openCalendar(page, { locale: 'nl', seed: seedExternal })
    await expect(page.getByTestId('filter-external')).toHaveText(/Mijn agenda’s/)
    await day(page, '2026-07-17').click()
    const external = page.locator('[data-testid="calendar-item"][data-type="external"]')
    await expect(external).toContainText('Privé')
    await expect(external).toContainText('Uit Sam Personal')
    await expect(external).toContainText('Alleen jij ziet dit.')
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await openCalendar(page, { seed: seedExternal })
    await day(page, '2026-07-17').click()
    await expect(page.locator('[data-type="external"][data-testid="calendar-item"]')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})
