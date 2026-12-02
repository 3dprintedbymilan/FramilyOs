import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { calendarNow, mockCalendarApi, newCalendarMock } from './mockCalendar'
import { makeConnection, mockCalendarSyncApi, newCalendarSyncMock } from './mockCalendarSync'
import type { CalendarSyncMock } from './mockCalendarSync'
import { at, mockEventsApi, newEventsMock, seedEvent } from './mockEvents'
import { mockFeedApi, newFeedMock } from './mockFeed'
import { makeNotification, mockNotifications } from './mockNotifications'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main summary, main input:not([type=checkbox]):not([type=radio]):not([type=hidden]), main textarea, dialog[open] button'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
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

test.describe('connected calendars card', () => {
  test('offers both providers and starts the OAuth flow', async ({ page }) => {
    const sync = await openProfile(page)
    await expect(card(page).getByRole('heading', { name: 'Connected calendars' })).toBeVisible()
    await expect(card(page).getByTestId('sync-connect-google')).toHaveText('Connect Google Calendar')
    await expect(card(page).getByTestId('sync-connect-microsoft')).toHaveText('Connect Outlook')
    await card(page).getByTestId('sync-connect-google').click()
    await expect(page).toHaveURL(/\/__oauth\/google\?state=mock$/)
    expect(sync.calls.some((call) => call.method === 'POST' && call.path === '/api/calendar/connections/google/start')).toBe(true)
  })

  test('hides providers that are not available', async ({ page }) => {
    await openProfile(page, { available: ['microsoft'] })
    await expect(card(page).getByTestId('sync-connect-microsoft')).toBeVisible()
    await expect(card(page).getByTestId('sync-connect-google')).toHaveCount(0)
  })

  test('always offers Apple iCloud and a calendar link, even when no OAuth provider is configured', async ({ page }) => {
    await openProfile(page, { available: [] })
    await expect(card(page).getByTestId('sync-none')).toHaveCount(0)
    await expect(card(page).getByTestId('sync-connect-google')).toHaveCount(0)
    await expect(card(page).getByTestId('sync-connect-icloud')).toHaveText('Connect Apple iCloud')
    await expect(card(page).getByTestId('sync-connect-ics')).toHaveText('Add a calendar link')
  })

  test('shows a connected account with its settings and saves toggles', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google')) })
    const google = card(page).getByTestId('sync-google')
    await expect(google.getByTestId('sync-account')).toHaveText('sam@gmail.example')
    await expect(google.getByTestId('sync-last')).toContainText('Last synced')
    await expect(card(page).getByTestId('sync-connect-google')).toHaveCount(0)
    await expect(card(page).getByTestId('sync-connect-microsoft')).toBeVisible()

    const events = google.getByTestId('sync-toggle-syncEvents')
    await expect(events).toBeChecked()
    await expect(events).toHaveAccessibleName(/Events/)
    await google.getByTestId('sync-toggle-showBusy').setChecked(true, { force: true })
    await expect(card(page).getByTestId('sync-notice')).toHaveText('Saved.')
    const put = sync.calls.find((call) => call.method === 'PUT')
    expect(put?.path).toBe('/api/calendar/connections/c-google')
    expect(put?.body).toEqual({ syncEvents: true, syncDates: true, showBusy: true, targetCalendarId: null, importCalendarIds: [], importEvents: false })
    expect(JSON.stringify(sync.calls)).not.toMatch(/token/i)
  })

  test('reverts a toggle and shows an error when saving fails', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('microsoft')) })
    sync.failNextAction = 1
    const dates = card(page).getByTestId('sync-toggle-syncDates')
    await dates.setChecked(false, { force: true })
    await expect(card(page).getByTestId('sync-error')).toBeVisible()
    await expect(dates).toBeChecked()
  })

  test('queues a sync and reports the rate limit', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google')) })
    await card(page).getByTestId('sync-now').click()
    await expect(card(page).getByTestId('sync-notice')).toHaveText('Sync has been scheduled.')
    sync.rateLimitSync = true
    await card(page).getByTestId('sync-now').click()
    await expect(card(page).getByTestId('sync-error')).toContainText('Try again in a minute')
  })

  test('disconnects only after confirmation', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google')) })
    await card(page).getByTestId('sync-disconnect').click()
    const dialog = page.getByRole('dialog')
    await expect(dialog).toContainText('Disconnect Google Calendar?')
    await expect(dialog).toContainText('copies of your Framily events')
    await page.getByTestId('sync-disconnect-cancel').click()
    expect(sync.calls.some((call) => call.method === 'DELETE')).toBe(false)
    await card(page).getByTestId('sync-disconnect').click()
    await page.getByTestId('sync-disconnect-confirm').click()
    await expect(card(page).getByTestId('sync-google')).toHaveCount(0)
    await expect(card(page).getByTestId('sync-notice')).toHaveText('Google Calendar was disconnected.')
    await expect(card(page).getByTestId('sync-connect-google')).toBeVisible()
    expect(sync.calls.some((call) => call.method === 'DELETE' && call.path === '/api/calendar/connections/c-google')).toBe(true)
  })

  test('shows a re-auth banner and reconnect button', async ({ page }) => {
    await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('microsoft', { status: 'needs_reauth' })) })
    await expect(card(page).getByTestId('sync-reauth')).toBeVisible()
    await card(page).getByTestId('sync-reconnect').click()
    await expect(page).toHaveURL(/\/__oauth\/microsoft/)
  })

  test('shows a sync problem without leaking error details', async ({ page }) => {
    await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google', { status: 'error', lastError: 'secret internal detail' })) })
    await expect(card(page).getByTestId('sync-last-error')).toBeVisible()
    await expect(card(page)).not.toContainText('secret internal detail')
  })

  test('shows an error state with retry', async ({ page }) => {
    const sync = await openProfile(page, { seed: (mock) => { mock.failList = 2 } })
    await expect(card(page).getByRole('alert')).toBeVisible()
    await card(page).getByRole('button', { name: /retry|try again/i }).click()
    await expect(card(page).getByTestId('sync-connect-google')).toBeVisible()
    expect(sync.calls.filter((call) => call.method === 'GET')).toHaveLength(3)
  })

  test('handles the connected return and clears the query', async ({ page }) => {
    await openProfile(page, { path: '/profile?calendar=connected', seed: (mock) => mock.connections.push(makeConnection('google')) })
    await expect(card(page).getByTestId('sync-notice')).toHaveText('Your calendar is connected. The first sync is running.')
    await expect(page).toHaveURL(/\/profile$/)
  })

  test('handles the error return and clears the query', async ({ page }) => {
    await openProfile(page, { path: '/profile?calendar=error' })
    await expect(card(page).getByTestId('sync-error')).toContainText('did not work')
    await expect(page).toHaveURL(/\/profile$/)
  })

  test('is available in Dutch', async ({ page }) => {
    await openProfile(page, { locale: 'nl', seed: (mock) => mock.connections.push(makeConnection('microsoft')) })
    await expect(card(page).getByRole('heading', { name: 'Gekoppelde agenda’s' })).toBeVisible()
    await expect(card(page).getByTestId('sync-connect-google')).toHaveText('Google Agenda koppelen')
    await expect(card(page).getByTestId('sync-toggle-showBusy')).toHaveAccessibleName(/Bezette tijden tonen bij plannen/)
  })

  test('fits a 375px screen', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await openProfile(page, { seed: (mock) => mock.connections.push(makeConnection('google', { status: 'needs_reauth', accountEmail: 'a.very.long.address.for.testing@gmail.example' })) })
    await expect(card(page).getByTestId('sync-google')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    await card(page).getByTestId('sync-disconnect').click()
    await tapTargetsOk(page)
  })
})

test.describe('busy hint while planning', () => {
  async function openEvents(page: Page, path: string, busy: boolean, locale?: 'nl') {
    const events = newEventsMock()
    seedEvent(events, { id: 'bbq', title: 'BBQ', startsAt: at(events, 2, 16), endsAt: at(events, 2, 18) })
    seedEvent(events, { id: 'free', title: 'Quiet', startsAt: at(events, 5, 16), endsAt: at(events, 5, 18) })
    const sync = newCalendarSyncMock()
    sync.connections.push(makeConnection('google', { showBusy: busy }))
    sync.busy.push({ start: at(events, 2, 15), end: at(events, 2, 17) })
    const feed = newFeedMock()
    await page.clock.setFixedTime(events.now)
    await mockSignedIn(page)
    if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'events'])])
    await mockFeedApi(page, feed)
    await mockEventsApi(page, events)
    await mockCalendarSyncApi(page, sync)
    await page.goto(path, { waitUntil: 'networkidle' })
    return sync
  }

  test('shows the hint on an event that overlaps a busy block', async ({ page }) => {
    await openEvents(page, '/spaces/s1/events/bbq', true)
    await expect(page.getByTestId('busy-hint')).toHaveText("You're busy at this time.")
  })

  test('is in Dutch', async ({ page }) => {
    await openEvents(page, '/spaces/s1/events/bbq', true, 'nl')
    await expect(page.getByTestId('busy-hint')).toHaveText('Je bent bezet op dit moment.')
  })

  test('stays hidden when the event does not overlap', async ({ page }) => {
    await openEvents(page, '/spaces/s1/events/free', true)
    await expect(page.getByTestId('event-heading')).toBeVisible()
    await expect(page.getByTestId('busy-hint')).toHaveCount(0)
  })

  test('stays hidden when show busy is off', async ({ page }) => {
    await openEvents(page, '/spaces/s1/events/bbq', false)
    await expect(page.getByTestId('event-heading')).toBeVisible()
    await expect(page.getByTestId('busy-hint')).toHaveCount(0)
  })

  test('updates on the new event form when the time changes', async ({ page }) => {
    const sync = await openEvents(page, '/spaces/s1/events/new', true)
    await page.getByLabel('Starts', { exact: true }).fill('2026-07-17T18:00')
    await expect(page.getByTestId('busy-hint')).toBeVisible()
    await page.getByLabel('Starts', { exact: true }).fill('2026-07-25T10:00')
    await expect(page.getByTestId('busy-hint')).toHaveCount(0)
    expect(sync.calls.some((call) => call.path === '/api/me/calendar/busy' && call.query.includes('from='))).toBe(true)
  })

  test('does not break the page when the busy request fails', async ({ page }) => {
    await openEvents(page, '/spaces/s1/events/new', true)
    await page.route('**/api/me/calendar/busy**', (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' }))
    await page.getByLabel('Starts', { exact: true }).fill('2026-07-17T17:00')
    await expect(page.getByTestId('event-form')).toBeVisible()
    await expect(page.getByTestId('busy-hint')).toHaveCount(0)
  })
})

test.describe('re-auth notification', () => {
  for (const [locale, text] of [[undefined, 'Google Calendar needs to be reconnected. Reconnect it in your profile.'], ['nl' as const, 'Google Agenda moet opnieuw gekoppeld worden. Doe dat via je profiel.']] as const) {
    test(`renders and links to the profile (${locale ?? 'en'})`, async ({ page }) => {
      await mockSignedIn(page)
      if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
      await mockNotifications(page, [makeNotification({ id: 'n-reauth', type: 'calendar.reauth_needed', spaceId: null, spaceName: null, payload: { provider: 'google' } })])
      await mockCalendarApi(page, newCalendarMock())
      await mockCalendarSyncApi(page, newCalendarSyncMock())
      await page.goto('/notifications', { waitUntil: 'networkidle' })
      const item = page.getByTestId('notification-item')
      await expect(item).toContainText(text)
      await item.locator('.notification__main').click()
      await expect(page).toHaveURL(/\/profile$/)
    })
  }
})
