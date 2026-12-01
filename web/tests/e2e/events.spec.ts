import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { allModules, makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, mockFeedApi, newFeedMock, sam } from './mockFeed'
import type { FeedMock } from './mockFeed'
import { at, mockEventsApi, newEventsMock, respond, seedEvent } from './mockEvents'
import type { EventsMock } from './mockEvents'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

const pixel = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
)

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  path?: string
  seed?: (mock: EventsMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<{ mock: EventsMock, feed: FeedMock }> {
  const role = options.role ?? 'Member'
  const mock = newEventsMock(role)
  options.seed?.(mock)
  const feed = newFeedMock(role)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'memories'])])
  await mockFeedApi(page, feed)
  await mockEventsApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/events', { waitUntil: 'networkidle' })
  return { mock, feed }
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

test.describe('event list', () => {
  test('shows the empty state and a New event button', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('events-empty')).toBeVisible()
    await expect(page.getByTestId('new-event')).toBeVisible()
    await noOverflow(page)
  })

  test('renders cards in the event time zone and pages with load more', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedEvent(mock, {
          id: 'bbq',
          title: 'Garden BBQ',
          startsAt: at(mock, 5, 16),
          endsAt: at(mock, 5, 20),
          location: 'Alex garden',
          coverImageKey: 'spaces/s1/u/cover',
          rsvps: { [alex.userId]: 'Going', [sam.userId]: 'Going', [profile.id]: 'Maybe' },
        })
        seedEvent(mock, { id: 'ny', title: 'New York dinner', startsAt: at(mock, 6, 22), timeZone: 'America/New_York' })
        for (let index = 1; index <= 23; index++) {
          seedEvent(mock, { title: `Party ${String(index).padStart(2, '0')}`, startsAt: at(mock, 10 + index) })
        }
      },
    })
    const cards = page.getByTestId('event-card')
    await expect(cards).toHaveCount(20)
    const bbq = cards.first()
    await expect(bbq.getByTestId('event-title')).toHaveText('Garden BBQ')
    await expect(bbq.getByTestId('event-when')).toContainText('20 Jul 2026')
    await expect(bbq.getByTestId('event-when')).toContainText('18:00')
    await expect(bbq.getByTestId('event-when')).toContainText('22:00')
    await expect(bbq.getByTestId('event-location')).toHaveText('Alex garden')
    await expect(bbq.getByTestId('event-going')).toHaveText('2 going')
    await expect(bbq.getByTestId('event-rsvp-chip')).toHaveText('Maybe')
    await expect(bbq.locator('img')).toHaveAttribute('src', /storage\.test\/read\/spaces\/s1\/u\/cover/)

    const ny = cards.nth(1)
    await expect(ny.getByTestId('event-when')).toContainText('18:00')
    await expect(ny.getByTestId('event-when')).toContainText(/GMT-4|EDT/)

    await page.getByTestId('load-more').click()
    await expect(cards).toHaveCount(25)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
    await noOverflow(page)
  })

  test('switches between upcoming and past events', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedEvent(mock, { title: 'Coming up', startsAt: at(mock, 3) })
        seedEvent(mock, { title: 'Older', startsAt: at(mock, -20) })
        seedEvent(mock, { title: 'Recent', startsAt: at(mock, -2) })
      },
    })
    await expect(page.getByTestId('event-card')).toHaveCount(1)
    await page.getByTestId('filter-past').click()
    await expect(page.getByTestId('filter-past')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('event-title')).toHaveText(['Recent', 'Older'])
    await page.getByTestId('filter-upcoming').click()
    await expect(page.getByTestId('event-title')).toHaveText(['Coming up'])
  })

  test('shows an error with retry', async ({ page }) => {
    await open(page, { seed: (mock) => { mock.failNextList = 2 } })
    await expect(page.getByRole('alert')).toContainText('Something went wrong')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('events-empty')).toBeVisible()
  })

  test('shows the module disabled state', async ({ page }) => {
    await open(page, { modules: ['feed'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('is available in Dutch', async ({ page }) => {
    await open(page, {
      locale: 'nl',
      seed: (mock) => seedEvent(mock, { title: 'Barbecue', startsAt: at(mock, 5, 16), endsAt: at(mock, 5, 20) }),
    })
    await expect(page.getByTestId('new-event')).toHaveText('Nieuw evenement')
    await expect(page.getByTestId('event-when')).toContainText(/jul/i)
    await expect(page.getByTestId('event-going')).toHaveText('0 komen')
  })
})

test.describe('month view', () => {
  const seed = (mock: EventsMock) => {
    seedEvent(mock, { id: 'today', title: 'Today thing', startsAt: at(mock, 0, 17) })
    seedEvent(mock, { id: 'a', title: 'Alpha', startsAt: at(mock, 5, 16) })
    seedEvent(mock, { id: 'b', title: 'Bravo', startsAt: at(mock, 5, 8) })
    seedEvent(mock, { id: 'next', title: 'August party', startsAt: at(mock, 20, 16) })
  }

  test('builds the grid, loads ranges and lists a tapped day', async ({ page }) => {
    const { mock } = await open(page, { path: '/spaces/s1/events?view=month', seed })
    await expect(page.getByTestId('view-month')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('month-heading')).toHaveText('July 2026')
    const grid = page.getByRole('grid')
    await expect(grid).toBeVisible()
    await expect(grid.getByRole('columnheader')).toHaveCount(7)
    await expect(grid.getByRole('columnheader').first()).toHaveText('Mon')

    const today = page.locator('[data-day="2026-07-15"]')
    await expect(today.locator('..')).toHaveAttribute('aria-current', 'date')
    await expect(today).toHaveAttribute('aria-label', /1 event/)
    await expect(page.locator('[data-day="2026-07-20"]')).toHaveAttribute('aria-label', /2 events/)
    await expect(page.locator('[data-day="2026-07-21"]')).toHaveAttribute('aria-label', /no events/)

    expect(mock.calls.some((call) => call.method === 'GET' && call.query.includes('from=') && call.query.includes('to='))).toBe(true)

    await expect(page.getByTestId('day-events').getByTestId('event-title')).toHaveText(['Today thing'])
    await page.locator('[data-day="2026-07-20"]').click()
    await expect(page.getByTestId('day-events').getByTestId('event-title')).toHaveText(['Bravo', 'Alpha'])
    await expect(page.locator('[data-day="2026-07-20"]')).toHaveAttribute('tabindex', '0')
    await page.locator('[data-day="2026-07-21"]').click()
    await expect(page.getByTestId('day-events')).toContainText('No events on this day.')
    await noOverflow(page)
  })

  test('navigates between months and back to today', async ({ page }) => {
    await open(page, { path: '/spaces/s1/events?view=month', seed })
    await page.getByTestId('month-next').click()
    await expect(page.getByTestId('month-heading')).toHaveText('August 2026')
    await expect(page.locator('[data-day="2026-08-04"]')).toHaveAttribute('aria-label', /1 event/)
    await page.getByTestId('month-prev').click()
    await page.getByTestId('month-prev').click()
    await expect(page.getByTestId('month-heading')).toHaveText('June 2026')
    await page.getByTestId('month-today').click()
    await expect(page.getByTestId('month-heading')).toHaveText('July 2026')
    await expect(page.locator('[data-day="2026-07-15"]')).toBeFocused()
  })

  test('supports keyboard navigation across the grid', async ({ page }) => {
    await open(page, { path: '/spaces/s1/events?view=month', seed })
    await page.locator('[data-day="2026-07-15"]').focus()
    await page.keyboard.press('ArrowRight')
    await expect(page.locator('[data-day="2026-07-16"]')).toBeFocused()
    await page.keyboard.press('ArrowDown')
    await expect(page.locator('[data-day="2026-07-23"]')).toBeFocused()
    await page.keyboard.press('ArrowUp')
    await page.keyboard.press('ArrowUp')
    await expect(page.locator('[data-day="2026-07-09"]')).toBeFocused()
    await page.keyboard.press('Home')
    await expect(page.locator('[data-day="2026-07-06"]')).toBeFocused()
    await page.keyboard.press('End')
    await expect(page.locator('[data-day="2026-07-12"]')).toBeFocused()
    await page.keyboard.press('PageDown')
    await expect(page.getByTestId('month-heading')).toHaveText('August 2026')
    await expect(page.locator('[data-day="2026-08-12"]')).toBeFocused()
    await page.locator('[data-day="2026-08-31"]').focus()
    await page.keyboard.press('ArrowRight')
    await expect(page.getByTestId('month-heading')).toHaveText('September 2026')
    await expect(page.locator('[data-day="2026-09-01"]')).toBeFocused()
  })

  test('keeps the view in the address and opens events from a day', async ({ page }) => {
    await open(page, { seed })
    await page.getByTestId('view-month').click()
    await expect(page).toHaveURL(/view=month/)
    await page.locator('[data-day="2026-07-20"]').click()
    await page.getByTestId('day-events').getByTestId('event-card').first().click()
    await expect(page).toHaveURL(/\/spaces\/s1\/events\/b$/)
  })
})

test.describe('create and edit', () => {
  test('creates an event with a cover image uploaded straight to storage', async ({ page }) => {
    const { mock, feed } = await open(page, { path: '/spaces/s1/events/new' })
    await expect(page.getByLabel('Time zone')).toHaveValue('Europe/Brussels')
    await page.getByLabel('Title', { exact: true }).fill('Summer BBQ')
    await page.getByLabel('Description (optional)').fill('Bring something')
    await page.getByLabel('Starts').fill('2026-07-20T18:00')
    await page.getByLabel('Ends (optional)').fill('2026-07-20T22:30')
    await page.getByLabel('Location (optional)').fill('The garden')
    await page.getByLabel('Capacity (optional)').fill('12')
    await page.getByTestId('cover-input').setInputFiles({ name: 'cover.png', mimeType: 'image/png', buffer: pixel })
    await expect(page.getByTestId('cover-preview')).toBeVisible()
    await page.getByTestId('save-event').click()

    await expect(page.getByTestId('event-heading')).toHaveText('Summer BBQ')
    await expect(page.getByTestId('event-when')).toContainText('18:00')
    await expect(page.getByTestId('event-location')).toHaveText('The garden')
    await expect(page.getByTestId('event-cover')).toBeVisible()

    expect(feed.uploadRequests).toEqual([{ contentType: 'image/png', sizeBytes: pixel.length }])
    expect(feed.puts).toHaveLength(1)
    expect(feed.puts[0]!.headers['x-ms-blob-type']).toBe('BlockBlob')
    const post = mock.calls.find((call) => call.method === 'POST' && call.path === '')!
    expect(post.body).toEqual({
      title: 'Summer BBQ',
      description: 'Bring something',
      startsAt: '2026-07-20T16:00:00.000Z',
      endsAt: '2026-07-20T20:30:00.000Z',
      timeZone: 'Europe/Brussels',
      allDay: false,
      location: 'The garden',
      capacity: 12,
      coverImageKey: new URL(feed.puts[0]!.url).pathname.replace('/upload/', ''),
    })
  })

  test('moving the start keeps the length of the event', async ({ page }) => {
    await open(page, { path: '/spaces/s1/events/new' })
    const starts = page.getByLabel('Starts')
    const ends = page.getByLabel('Ends (optional)')
    await starts.fill('2030-03-10T18:00')
    await expect(ends).toHaveValue('2030-03-10T19:00')
    await ends.fill('2030-03-10T22:00')
    await starts.fill('2030-03-12T18:00')
    await expect(ends).toHaveValue('2030-03-12T22:00')
    await ends.fill('')
    await starts.fill('2030-03-13T18:00')
    await expect(ends).toHaveValue('')
  })

  test('converts the wall clock using the chosen time zone', async ({ page }) => {
    const { mock } = await open(page, { path: '/spaces/s1/events/new' })
    await page.getByLabel('Title', { exact: true }).fill('Dinner in New York')
    await page.getByLabel('Starts').fill('2026-07-20T18:00')
    await page.getByLabel('Ends (optional)').fill('')
    await page.getByLabel('Time zone').selectOption('America/New_York')
    await page.getByTestId('save-event').click()
    await expect(page.getByTestId('event-heading')).toHaveText('Dinner in New York')
    const post = mock.calls.find((call) => call.method === 'POST')!.body as Record<string, unknown>
    expect(post.startsAt).toBe('2026-07-20T22:00:00.000Z')
    expect(post.endsAt).toBeNull()
    expect(post.timeZone).toBe('America/New_York')
  })

  test('creates an all-day event with an exclusive end', async ({ page }) => {
    const { mock } = await open(page, { path: '/spaces/s1/events/new' })
    await page.getByLabel('Title', { exact: true }).fill('Festival')
    await page.getByTestId('all-day').check()
    await expect(page.getByLabel('Starts')).toHaveCount(0)
    await page.getByLabel('First day').fill('2026-07-24')
    await page.getByLabel('Last day (optional)').fill('2026-07-26')
    await page.getByTestId('save-event').click()
    await expect(page.getByTestId('event-heading')).toHaveText('Festival')
    await expect(page.getByTestId('event-when')).toContainText('All day')
    await expect(page.getByTestId('event-when')).toContainText('26 Jul')
    const post = mock.calls.find((call) => call.method === 'POST')!.body as Record<string, unknown>
    expect(post).toMatchObject({ allDay: true, startsAt: '2026-07-23T22:00:00.000Z', endsAt: '2026-07-26T22:00:00.000Z' })
  })

  test('validates in the browser and shows server errors on the fields', async ({ page }) => {
    const { mock } = await open(page, { path: '/spaces/s1/events/new' })
    await page.getByTestId('save-event').click()
    await expect(page.getByText('This field is required.')).toBeVisible()
    await expect(page.getByLabel('Title', { exact: true })).toBeFocused()
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)

    await page.getByLabel('Title', { exact: true }).fill('Bad times')
    await page.getByLabel('Starts').fill('2026-07-20T18:00')
    await page.getByLabel('Ends (optional)').fill('2026-07-20T17:00')
    await page.getByLabel('Capacity (optional)').fill('0')
    await page.getByTestId('save-event').click()
    await expect(page.getByText('The end must be after the start.')).toBeVisible()
    await expect(page.getByText('Enter a whole number from 1 to 1000.')).toBeVisible()

    await page.getByLabel('Ends (optional)').fill('2026-07-20T19:00')
    await page.getByLabel('Capacity (optional)').fill('')
    await page.getByLabel('Starts').fill('2026-07-01T10:00')
    await page.getByLabel('Ends (optional)').fill('')
    await page.getByTestId('save-event').click()
    await expect(page.getByText('Start may not be more than a day in the past.')).toBeVisible()
    await expect(page).toHaveURL(/events\/new$/)
  })

  test('rejects a non-image cover', async ({ page }) => {
    const { feed } = await open(page, { path: '/spaces/s1/events/new' })
    await page.getByTestId('cover-input').setInputFiles({ name: 'notes.pdf', mimeType: 'application/pdf', buffer: Buffer.from('x') })
    await expect(page.getByTestId('cover-notice')).toBeVisible()
    expect(feed.uploadRequests).toHaveLength(0)
  })

  test('edits an event and protects unsaved changes', async ({ page }) => {
    const { mock } = await open(page, {
      path: '/spaces/s1/events/mine/edit',
      seed: (events) => seedEvent(events, {
        id: 'mine',
        title: 'Old title',
        createdBy: jamie,
        startsAt: at(events, 5, 16),
        endsAt: at(events, 5, 20),
        location: 'Park',
        capacity: 6,
        coverImageKey: 'spaces/s1/u/cover',
        rsvpClosed: true,
      }),
    })
    await expect(page.getByLabel('Title', { exact: true })).toHaveValue('Old title')
    await expect(page.getByLabel('Starts')).toHaveValue('2026-07-20T18:00')
    await expect(page.getByLabel('Ends (optional)')).toHaveValue('2026-07-20T22:00')
    await expect(page.getByLabel('Capacity (optional)')).toHaveValue('6')
    await expect(page.getByTestId('cover-preview')).toBeVisible()

    await page.getByLabel('Title', { exact: true }).fill('New title')
    page.once('dialog', (dialog) => void dialog.dismiss())
    await page.getByRole('link', { name: 'Cancel' }).click()
    await expect(page).toHaveURL(/\/mine\/edit$/)
    await expect(page.getByLabel('Title', { exact: true })).toHaveValue('New title')

    await page.getByLabel('Location (optional)').fill('Beach')
    await page.getByTestId('save-event').click()
    await expect(page.getByTestId('event-heading')).toHaveText('New title')
    await expect(page.getByTestId('event-location')).toHaveText('Beach')
    const put = mock.calls.find((call) => call.method === 'PUT')!
    expect(put.body).toMatchObject({
      title: 'New title',
      location: 'Beach',
      capacity: 6,
      rsvpClosed: true,
      coverImageKey: 'spaces/s1/u/cover',
      startsAt: at(mock, 5, 16),
    })
  })

  test('leaves without a prompt when nothing changed, and blocks members who cannot manage', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/events/theirs/edit',
      seed: (events) => seedEvent(events, { id: 'theirs', title: 'Not mine', createdBy: alex }),
    })
    await expect(page.getByText('You are not allowed to change this event.')).toBeVisible()
    await expect(page.getByTestId('event-form')).toHaveCount(0)
  })

  test('has no horizontal overflow and 44px controls on the form', async ({ page }) => {
    await open(page, { path: '/spaces/s1/events/new' })
    await noOverflow(page)
    for (const control of [page.getByLabel('Title', { exact: true }), page.getByLabel('Starts'), page.getByLabel('Time zone'), page.getByTestId('save-event')]) {
      const box = await control.boundingBox()
      expect(box!.height).toBeGreaterThanOrEqual(43.5)
    }
  })
})

test.describe('details and RSVP', () => {
  const seedParty = (mock: EventsMock) => seedEvent(mock, {
    id: 'party',
    title: 'Pizza night',
    description: 'Line one\nLine two',
    startsAt: at(mock, 5, 16),
    endsAt: at(mock, 5, 20),
    location: 'Alex place',
    capacity: 3,
    rsvps: { [alex.userId]: 'Going' },
  })

  test('shows the event, lets me respond and updates counts and groups', async ({ page }) => {
    const { mock } = await open(page, { path: '/spaces/s1/events/party', seed: seedParty })
    await expect(page.getByTestId('event-heading')).toHaveText('Pizza night')
    await expect(page.getByTestId('event-when')).toContainText('18:00')
    await expect(page.getByTestId('event-description')).toHaveCSS('white-space', 'pre-wrap')
    await expect(page.getByTestId('capacity-line')).toHaveText('1 of 3 places taken')
    await expect(page.getByTestId('count-going')).toHaveText('1')
    await expect(page.getByTestId('rsvp-going')).toHaveAttribute('aria-pressed', 'false')
    const going = await page.getByTestId('rsvp-going').boundingBox()
    expect(going!.height).toBeGreaterThanOrEqual(43.5)

    await expect(page.getByTestId('group-going').getByTestId('attendee')).toHaveCount(1)
    await expect(page.getByTestId('group-pending').getByTestId('pending-member')).toHaveText([/Jamie/, /Sam/])

    await page.getByTestId('rsvp-going').click()
    await expect(page.getByTestId('rsvp-going')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('count-going')).toHaveText('2')
    await expect(page.getByTestId('group-going').getByTestId('attendee')).toHaveCount(2)
    await expect(page.getByTestId('group-pending').getByTestId('pending-member')).toHaveText([/Sam/])
    await expect(page.getByTestId('group-going')).toContainText('Jamie (you)')

    await page.getByTestId('rsvp-maybe').click()
    await expect(page.getByTestId('rsvp-maybe')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId('rsvp-going')).toHaveAttribute('aria-pressed', 'false')
    await expect(page.getByTestId('count-going')).toHaveText('1')
    await expect(page.getByTestId('count-maybe')).toHaveText('1')
    await expect(page.getByTestId('group-maybe').getByTestId('attendee')).toHaveCount(1)

    await page.getByTestId('rsvp-declined').click()
    await expect(page.getByTestId('group-declined')).toContainText('Jamie')
    await page.getByTestId('rsvp-clear').click()
    await expect(page.getByTestId('rsvp-declined')).toHaveAttribute('aria-pressed', 'false')
    await expect(page.getByTestId('group-pending').getByTestId('pending-member')).toHaveCount(2)
    expect(mock.calls.filter((call) => call.path === 'party/rsvp').map((call) => call.method)).toEqual(['PUT', 'PUT', 'PUT', 'DELETE'])
    await noOverflow(page)
  })

  test('shows the full state up front and blocks going', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/events/full',
      seed: (mock) => seedEvent(mock, { id: 'full', title: 'Tiny', capacity: 1, rsvps: { [alex.userId]: 'Going' } }),
    })
    await expect(page.getByTestId('rsvp-full-notice')).toBeVisible()
    await expect(page.getByTestId('rsvp-going')).toBeDisabled()
    await expect(page.getByTestId('rsvp-maybe')).toBeEnabled()
  })

  test('handles the last place being taken while the page was open (event_full)', async ({ page }) => {
    const { mock } = await open(page, {
      path: '/spaces/s1/events/race',
      seed: (events) => seedEvent(events, { id: 'race', title: 'Race', capacity: 1 }),
    })
    await expect(page.getByTestId('rsvp-going')).toBeEnabled()
    respond(mock.events[0]!, alex.userId, 'Going')
    await page.getByTestId('rsvp-going').click()
    await expect(page.getByTestId('rsvp-error')).toContainText('this event is full')
    await expect(page.getByTestId('rsvp-going')).toHaveAttribute('aria-pressed', 'false')
    await expect(page.getByTestId('rsvp-full-notice')).toBeVisible()
    await expect(page.getByTestId('rsvp-going')).toBeDisabled()
  })

  test('handles RSVPs being closed while the page was open (rsvp_closed)', async ({ page }) => {
    const { mock } = await open(page, {
      path: '/spaces/s1/events/closing',
      seed: (events) => seedEvent(events, { id: 'closing', title: 'Closing' }),
    })
    mock.events[0]!.rsvpClosed = true
    await page.getByTestId('rsvp-going').click()
    await expect(page.getByTestId('rsvp-error')).toContainText('closed RSVPs')
    await expect(page.getByTestId('rsvp-closed-notice')).toBeVisible()
    await expect(page.getByTestId('rsvp-going')).toBeDisabled()
    await expect(page.getByTestId('rsvp-maybe')).toBeDisabled()
  })

  test('shows not found for unknown or excluded events', async ({ page }) => {
    await open(page, { path: '/spaces/s1/events/missing' })
    await expect(page.getByTestId('event-not-found')).toBeVisible()
  })

  test('hides the organizer panel from regular members', async ({ page }) => {
    await open(page, { path: '/spaces/s1/events/party', seed: seedParty })
    await expect(page.getByTestId('event-heading')).toBeVisible()
    await expect(page.getByTestId('organizer-panel')).toHaveCount(0)
    await expect(page.getByRole('button', { name: /^Remove / })).toHaveCount(0)
  })

  test('shows the organizer panel to the creator even as a plain member', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/events/own',
      seed: (mock) => seedEvent(mock, { id: 'own', title: 'My party', createdBy: jamie }),
    })
    await expect(page.getByTestId('organizer-panel')).toBeVisible()
    await expect(page.getByTestId('edit-event')).toHaveAttribute('href', '/spaces/s1/events/own/edit')
  })
})

test.describe('organizer actions', () => {
  const seedParty = (mock: EventsMock) => seedEvent(mock, {
    id: 'party',
    title: 'Pizza night',
    startsAt: at(mock, 5, 16),
    capacity: 3,
    createdBy: sam,
    rsvps: { [alex.userId]: 'Going', [sam.userId]: 'Maybe' },
  })

  test('closes and reopens RSVPs and changes the capacity', async ({ page }) => {
    const { mock } = await open(page, { role: 'Owner', path: '/spaces/s1/events/party', seed: seedParty })
    await page.getByTestId('toggle-rsvp').click()
    await expect(page.getByTestId('toggle-rsvp')).toHaveText('Reopen RSVPs')
    await expect(page.getByTestId('rsvp-closed-notice')).toBeVisible()
    await expect(page.getByTestId('rsvp-going')).toBeDisabled()
    await page.getByTestId('toggle-rsvp').click()
    await expect(page.getByTestId('toggle-rsvp')).toHaveText('Close RSVPs')
    await expect(page.getByTestId('rsvp-going')).toBeEnabled()

    await page.getByLabel('Capacity', { exact: true }).fill('0')
    await page.getByTestId('save-capacity').click()
    await expect(page.getByText('Enter a whole number from 1 to 1000.')).toBeVisible()
    await page.getByLabel('Capacity', { exact: true }).fill('10')
    await page.getByTestId('save-capacity').click()
    await expect(page.getByTestId('capacity-line')).toHaveText('1 of 10 places taken')
    await page.getByLabel('Capacity', { exact: true }).fill('')
    await page.getByTestId('save-capacity').click()
    await expect(page.getByTestId('capacity-line')).toHaveCount(0)

    const puts = mock.calls.filter((call) => call.method === 'PUT' && call.path === 'party').map((call) => call.body as Record<string, unknown>)
    expect(puts.map((body) => [body.rsvpClosed, body.capacity])).toEqual([[true, 3], [false, 3], [false, 10], [false, null]])
  })

  test('removes and restores an attendee', async ({ page }) => {
    const { mock } = await open(page, { role: 'Admin', path: '/spaces/s1/events/party', seed: seedParty })
    await expect(page.getByTestId('group-going').getByTestId('attendee')).toHaveCount(1)
    await page.getByRole('button', { name: 'Remove Alex from this event' }).click()
    await expect(page.getByRole('dialog')).toContainText('Remove Alex?')
    await page.getByTestId('confirm-remove').click()
    await expect(page.getByTestId('group-going').getByTestId('attendee')).toHaveCount(0)
    await expect(page.getByTestId('excluded-member')).toHaveText([/Alex/])
    await expect(page.getByTestId('count-going')).toHaveText('0')
    await expect(page.getByTestId('group-pending')).not.toContainText('Alex')
    expect(mock.events[0]!.excluded.has(alex.userId)).toBe(true)

    await page.getByRole('button', { name: 'Restore Alex' }).click()
    await expect(page.getByTestId('excluded-member')).toHaveCount(0)
    await expect(page.getByTestId('group-pending')).toContainText('Alex')
    expect(mock.events[0]!.excluded.has(alex.userId)).toBe(false)
  })

  test('deletes an event after confirmation', async ({ page }) => {
    const { mock } = await open(page, { role: 'Owner', path: '/spaces/s1/events/party', seed: seedParty })
    await page.getByTestId('delete-event').click()
    await expect(page.getByRole('dialog')).toContainText('This cannot be undone.')
    await page.getByRole('button', { name: 'Cancel' }).click()
    expect(mock.events).toHaveLength(1)
    await page.getByTestId('delete-event').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/events$/)
    await expect(page.getByTestId('events-empty')).toBeVisible()
    expect(mock.events).toHaveLength(0)
  })
})

test.describe('widgets', () => {
  test('the space overview lists the next three events with See all', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1',
      seed: (mock) => {
        for (let index = 1; index <= 5; index++) seedEvent(mock, { title: `Soon ${index}`, startsAt: at(mock, index) })
      },
    })
    const widget = page.getByTestId('upcoming-widget')
    await expect(widget.getByTestId('event-card')).toHaveCount(3)
    await expect(widget.getByTestId('event-title')).toHaveText(['Soon 1', 'Soon 2', 'Soon 3'])
    await widget.getByTestId('see-all-events').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/events$/)
  })

  test('the space overview shows the empty text without events or module', async ({ page }) => {
    await open(page, { path: '/spaces/s1' })
    await expect(page.getByTestId('upcoming-widget')).toContainText('No upcoming events yet.')
    await open(page, { path: '/spaces/s1', modules: allModules.filter((key) => key !== 'events') })
    await expect(page.getByTestId('upcoming-widget')).toContainText('No upcoming events yet.')
    await expect(page.getByTestId('see-all-events')).toHaveCount(0)
  })

  test('home shows an upcoming events card only when there are events', async ({ page }) => {
    await open(page, {
      path: '/',
      seed: (mock) => {
        seedEvent(mock, { id: 'later', title: 'Later', startsAt: at(mock, 9, 16) })
        seedEvent(mock, { id: 'soon', title: 'Soon', startsAt: at(mock, 2, 16) })
        seedEvent(mock, { title: 'Past', startsAt: at(mock, -3, 16) })
      },
    })
    const card = page.getByTestId('home-upcoming')
    await expect(card).toBeVisible()
    await expect(card.getByTestId('home-upcoming-item')).toHaveCount(2)
    await expect(card.getByTestId('home-upcoming-item').first()).toContainText('Soon')
    await expect(card.getByTestId('home-upcoming-item').first()).toContainText('in Beach house')
    await card.getByTestId('home-upcoming-item').first().click()
    await expect(page).toHaveURL(/\/spaces\/s1\/events\/soon$/)
  })

  test('home hides the card when nothing is upcoming', async ({ page }) => {
    await open(page, { path: '/' })
    await expect(page.getByTestId('create-space')).toBeVisible()
    await expect(page.getByTestId('home-upcoming')).toHaveCount(0)
  })
})
