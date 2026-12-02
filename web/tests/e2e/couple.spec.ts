import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex } from './mockFeed'
import { coupleNow, makeCoupleSpace, mockCoupleApi, newCoupleMock, seedEntry, seedIdea, seedNote } from './mockCouple'
import type { CoupleMock } from './mockCouple'
import { makeNotification, mockNotifications } from './mockNotifications'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  path?: string
  seed?: (mock: CoupleMock) => void
  archived?: boolean
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<CoupleMock> {
  const space = makeCoupleSpace()
  if (options.archived) space.status = 'Archived'
  const mock = newCoupleMock(space)
  options.seed?.(mock)
  await page.clock.setFixedTime(coupleNow)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [space])
  await mockCoupleApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/couple', { waitUntil: 'networkidle' })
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

const calls = (mock: CoupleMock, method: string, pattern: RegExp) => mock.calls.filter((call) => call.method === method && pattern.test(call.path))
const lastCall = (mock: CoupleMock, method: string, pattern: RegExp) => calls(mock, method, pattern).at(-1)
const together = (mock: CoupleMock) => {
  mock.startDate = '2026-03-01'
  mock.nickname = 'Us two'
}

test.describe('couple overview', () => {
  test('shows days together, the next milestone and the dashboard cards', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        together(mock)
        mock.upcoming = [{ type: 'event', id: 'ev1', spaceId: 's1', title: 'Dinner at Rosa', start: '2026-07-20T17:00:00Z', end: null, allDay: false, timeZone: 'Europe/Brussels', myRsvp: 'Going', turning: null, kind: null, userId: null }]
        seedEntry(mock, { title: 'Beach day', date: '2026-07-01' })
        seedIdea(mock, { title: 'Picnic' })
        seedIdea(mock, { title: 'Cooking class', status: 'Planned', plannedFor: '2026-07-25T17:00:00Z' })
        seedNote(mock, { visibility: 'Shared' })
        seedNote(mock, { visibility: 'Mine' })
        seedNote(mock, { owner: alex.userId, visibility: 'Mine' })
      },
    })
    await expect(page.getByRole('heading', { level: 2, name: 'Us' })).toBeVisible()
    await expect(page.getByTestId('couple-title')).toHaveText('Us two')
    await expect(page.getByTestId('days-together')).toHaveText('136 days together')
    await expect(page.getByTestId('next-milestone')).toContainText('200 days together')
    await expect(page.getByTestId('next-milestone-countdown')).toHaveText('In 64 days')
    await expect(page.getByTestId('next-anniversary')).toContainText('1 year together')
    await expect(page.getByTestId('upcoming-item')).toContainText('Dinner at Rosa')
    await expect(page.getByTestId('recent-entry')).toContainText('Beach day')
    await expect(page.getByTestId('planned-date-night')).toContainText('Cooking class')
    await expect(page.getByTestId('idea-count')).toHaveText('1 idea saved')
    await expect(page.getByTestId('shared-notes-count')).toHaveText('1 shared note')
  })

  test('invites to set a start date when there is none, with empty cards', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('set-start-date')).toBeVisible()
    await expect(page.getByTestId('upcoming-empty')).toBeVisible()
    await expect(page.getByTestId('recent-empty')).toBeVisible()
    await expect(page.getByTestId('random-idea')).toHaveCount(0)
    await page.getByTestId('set-start-date').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/couple\/settings$/)
  })

  test('surprises with a random idea', async ({ page }) => {
    await open(page, { seed: (mock) => { seedIdea(mock, { title: 'Stargazing' }) } })
    await page.getByTestId('random-idea').click()
    await expect(page.getByTestId('random-result')).toContainText('Stargazing')
  })

  test('shows an error with retry', async ({ page }) => {
    await open(page, { seed: (mock) => { mock.failNextOverview = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load your couple space.')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('couple-hero')).toBeVisible()
  })

  test('is reachable from the space home and is not available in other space types', async ({ page }) => {
    await open(page, { path: '/spaces/s1' })
    await page.getByTestId('module-tile').filter({ hasText: 'Couple' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/couple$/)
    const friends = makeSpace('s2', 'Crew', 'Owner', ['couple'])
    await mockSpacesApi(page, [friends])
    await page.goto('/spaces/s2/couple', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('couple-not-available')).toContainText('Only for couple spaces')
  })

  test('works on a phone without overflow and with big tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 800 })
    await open(page, { seed: (mock) => { together(mock); seedIdea(mock) } })
    await expect(page.getByTestId('days-together')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })

  test('renders in Dutch', async ({ page }) => {
    await open(page, { locale: 'nl', seed: together })
    await expect(page.getByTestId('days-together')).toHaveText('136 dagen samen')
    await expect(page.getByTestId('next-milestone-countdown')).toHaveText('Over 64 dagen')
  })
})

test.describe('timeline', () => {
  const path = '/spaces/s1/couple/timeline'

  test('lists entries and reached milestones newest first, grouped by year', async ({ page }) => {
    await open(page, {
      path,
      seed: (mock) => {
        mock.startDate = '2025-12-01'
        seedEntry(mock, { title: 'Beach day', date: '2026-07-01', body: 'Sun and ice cream' })
        seedEntry(mock, { title: 'First trip', date: '2025-08-10', kind: 'Trip' })
      },
    })
    await expect(page.getByRole('heading', { level: 3, name: '2026' })).toBeVisible()
    await expect(page.getByRole('heading', { level: 3, name: '2025' })).toBeVisible()
    await expect(page.getByTestId('timeline-milestone')).toHaveCount(2)
    await expect(page.getByTestId('timeline-milestone').first()).toContainText('200 days')
    await expect(page.getByTestId('timeline-entry').first()).toContainText('Beach day')
    await expect(page.getByTestId('timeline-entry').first()).toContainText('Sun and ice cream')
    await expect(page.getByTestId('timeline-entry').nth(1)).toContainText('Trip')
  })

  test('shows empty and error states', async ({ page }) => {
    await open(page, { path, seed: (mock) => { mock.failNextTimeline = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load your couple space.')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('timeline-empty')).toContainText('Your story starts here')
  })

  test('adds an entry with a date and photos from Memories', async ({ page }) => {
    const mock = await open(page, { path, seed: (state) => { state.media = [{ id: 'm1', caption: 'Sunset' }, { id: 'm2', caption: 'Pier' }] } })
    await page.getByTestId('add-entry').click()
    await page.getByTestId('entry-submit').click()
    await expect(page.getByRole('alert')).toContainText('This field is required.')
    await page.getByTestId('entry-title').fill('Weekend away')
    await page.getByTestId('entry-date').fill('2026-07-10')
    await page.getByTestId('entry-kind').selectOption('Trip')
    await page.getByTestId('entry-body').fill('Lovely')
    await page.getByRole('button', { name: 'Sunset' }).click()
    await expect(page.getByRole('button', { name: 'Sunset' })).toHaveAttribute('aria-pressed', 'true')
    await page.getByTestId('entry-submit').click()
    await expect(page.getByTestId('timeline-entry')).toContainText('Weekend away')
    expect(lastCall(mock, 'POST', /^couple\/timeline$/)?.body).toEqual({ title: 'Weekend away', body: 'Lovely', date: '2026-07-10', kind: 'Trip', mediaItemIds: ['m1'] })
    await expect(page.getByTestId('entry-form')).toHaveCount(0)
  })

  test('edits and deletes an entry after confirming', async ({ page }) => {
    const mock = await open(page, { path, seed: (state) => { seedEntry(state, { id: 'e1', title: 'Beach day', date: '2026-07-01' }) } })
    await page.getByTestId('edit-entry').click()
    await page.getByTestId('entry-title').fill('Beach day with friends')
    await page.getByTestId('entry-submit').click()
    await expect(page.getByTestId('entry-title-text')).toHaveText('Beach day with friends')
    expect(lastCall(mock, 'PUT', /^couple\/timeline\/e1$/)).toBeTruthy()
    await page.getByTestId('delete-entry').click()
    await page.getByRole('button', { name: 'Cancel' }).click()
    await expect(page.getByTestId('timeline-entry')).toHaveCount(1)
    await page.getByTestId('delete-entry').click()
    await page.getByTestId('confirm-delete-entry').click()
    await expect(page.getByTestId('timeline-empty')).toBeVisible()
    expect(lastCall(mock, 'DELETE', /^couple\/timeline\/e1$/)).toBeTruthy()
  })

  test('loads more entries', async ({ page }) => {
    await open(page, { path, seed: (mock) => { for (let n = 0; n < 22; n++) seedEntry(mock, { title: `Moment ${n}`, date: `2026-06-${String(n + 1).padStart(2, '0')}` }) } })
    await expect(page.getByTestId('timeline-entry')).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(page.getByTestId('timeline-entry')).toHaveCount(22)
  })
})

test.describe('private notes', () => {
  const path = '/spaces/s1/couple/notes'

  test('keeps the partner private notes out of sight and explains who can read what', async ({ page }) => {
    await open(page, {
      path,
      seed: (mock) => {
        seedNote(mock, { body: 'My secret plan', title: 'Surprise' })
        seedNote(mock, { owner: alex.userId, body: 'Partner private text', visibility: 'Mine' })
        seedNote(mock, { owner: alex.userId, body: 'Partner shared text', visibility: 'Shared' })
      },
    })
    await expect(page.getByTestId('privacy-note')).toContainText('Only you can see this')
    await expect(page.getByTestId('note')).toHaveCount(1)
    await expect(page.getByTestId('note')).toContainText('My secret plan')
    await expect(page.getByTestId('note-visibility')).toHaveText('Only you')
    await page.getByTestId('tab-shared').click()
    await expect(page.getByTestId('note')).toHaveCount(1)
    await expect(page.getByTestId('note')).toContainText('Partner shared text')
    await expect(page.getByTestId('note-visibility')).toHaveText('Shared with you')
    await expect(page.getByTestId('edit-note')).toHaveCount(0)
    await expect(page.locator('body')).not.toContainText('Partner private text')
  })

  test('creates a private note by default and asks before sharing', async ({ page }) => {
    const mock = await open(page, { path })
    await expect(page.getByTestId('notes-empty')).toBeVisible()
    await page.getByTestId('add-note').click()
    await expect(page.getByTestId('visibility-Mine')).toBeChecked()
    await page.getByTestId('note-submit').click()
    await expect(page.getByRole('alert')).toContainText('This field is required.')
    await page.getByTestId('note-body').fill('Remember the tickets')
    await page.getByTestId('note-submit').click()
    await expect(page.getByTestId('note')).toContainText('Remember the tickets')
    expect(lastCall(mock, 'POST', /^couple\/notes$/)?.body).toEqual({ title: null, body: 'Remember the tickets', visibility: 'Mine' })

    await page.getByTestId('edit-note').click()
    await page.getByTestId('visibility-Shared').check()
    await page.getByTestId('note-submit').click()
    await expect(page.getByRole('dialog')).toContainText('Share this note?')
    await page.getByTestId('share-cancel').click()
    expect(calls(mock, 'PUT', /^couple\/notes\//)).toHaveLength(0)
    await page.getByTestId('note-submit').click()
    await page.getByTestId('share-confirm').click()
    await expect(page.getByTestId('note-form')).toHaveCount(0)
    expect(lastCall(mock, 'PUT', /^couple\/notes\//)?.body).toMatchObject({ visibility: 'Shared' })
    await expect(page.getByTestId('note-visibility')).toHaveText('Shared by you')
  })

  test('deletes a note after confirming and shows load errors', async ({ page }) => {
    const mock = await open(page, { path, seed: (state) => { seedNote(state, { id: 'n1', body: 'Bye' }); state.failNextNotes = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load your couple space.')
    await page.getByRole('button', { name: 'Try again' }).click()
    await page.getByTestId('delete-note').click()
    await page.getByTestId('confirm-delete-note').click()
    await expect(page.getByTestId('notes-empty')).toBeVisible()
    expect(lastCall(mock, 'DELETE', /^couple\/notes\/n1$/)).toBeTruthy()
  })

  test('has a lock icon text and fits a phone', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 800 })
    await open(page, { path, seed: (mock) => { seedNote(mock, { body: 'x'.repeat(300) }) } })
    await expect(page.getByTestId('privacy-note').locator('svg')).toHaveAttribute('aria-hidden', 'true')
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('date nights', () => {
  const path = '/spaces/s1/couple/date-nights'

  test('adds an idea with a cost and place', async ({ page }) => {
    const mock = await open(page, { path })
    await expect(page.getByTestId('ideas-empty')).toBeVisible()
    await page.getByTestId('add-idea').click()
    await page.getByTestId('idea-submit').click()
    await expect(page.getByRole('alert')).toContainText('This field is required.')
    await page.getByTestId('idea-title').fill('Picnic')
    await page.getByTestId('idea-location').fill('City park')
    await page.getByTestId('idea-cost').fill('12.50')
    await page.getByTestId('idea-submit').click()
    await expect(page.getByTestId('idea')).toContainText('Picnic')
    await expect(page.getByTestId('idea')).toContainText('City park')
    await expect(page.getByTestId('idea')).toContainText('€12.50')
    expect(lastCall(mock, 'POST', /^couple\/date-nights$/)?.body).toEqual({ title: 'Picnic', notes: null, location: 'City park', estimatedCostCents: 1250 })
  })

  test('plans an idea in a time zone and then marks it done with a rating', async ({ page }) => {
    const mock = await open(page, { path, seed: (state) => { seedIdea(state, { id: 'd1', title: 'Cooking class' }) } })
    await page.getByTestId('plan-idea').click()
    await page.getByTestId('plan-start').fill('2026-07-25T19:30')
    await page.getByTestId('plan-zone').selectOption('Europe/Brussels')
    await page.getByTestId('plan-duration').fill('90')
    await page.getByTestId('plan-submit').click()
    await expect(page.getByTestId('section-Planned')).toContainText('Cooking class')
    await expect(page.getByTestId('idea-when')).toContainText('25 Jul 2026')
    expect(lastCall(mock, 'POST', /^couple\/date-nights\/d1\/plan$/)?.body).toEqual({ startsAt: '2026-07-25T17:30:00.000Z', timeZone: 'Europe/Brussels', durationMinutes: 90 })

    await page.getByTestId('done-idea').click()
    await page.getByTestId('rating-4').check()
    await page.getByTestId('done-submit').click()
    await expect(page.getByTestId('section-Done')).toContainText('Cooking class')
    await expect(page.getByTestId('idea-rating')).toHaveText('Rated 4 out of 5')
    expect(lastCall(mock, 'POST', /^couple\/date-nights\/d1\/done$/)?.body).toEqual({ rating: 4 })
  })

  test('picks a random idea, tells when there is none, and deletes', async ({ page }) => {
    await open(page, { path, seed: (state) => { seedIdea(state, { id: 'd1', title: 'Stargazing' }) } })
    await page.getByTestId('random-idea').click()
    await expect(page.getByTestId('random-result')).toContainText('Stargazing')
    await page.getByTestId('delete-idea').click()
    await page.getByTestId('confirm-delete-idea').click()
    await expect(page.getByTestId('ideas-empty')).toBeVisible()
    await page.getByTestId('random-idea').click()
    await expect(page.getByTestId('random-none')).toBeVisible()
  })

  test('shows a plan error and keeps the dialog open', async ({ page }) => {
    await open(page, { path, seed: (state) => { seedIdea(state, { id: 'd1' }); state.forceError = { match: /plan$/, status: 500 } } })
    await page.getByTestId('plan-idea').click()
    await page.getByTestId('plan-submit').click()
    await expect(page.getByTestId('plan-error')).toContainText('Could not plan')
    await expect(page.getByTestId('plan-form')).toBeVisible()
  })

  test('fits a phone', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 800 })
    await open(page, { path, seed: (state) => { seedIdea(state, { title: 'A very long idea title that should wrap nicely on small screens', notes: 'Notes' }) } })
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('settings and ending the relationship', () => {
  const path = '/spaces/s1/couple/settings'

  test('saves the start date and nickname, and clears the start date', async ({ page }) => {
    const mock = await open(page, { path, seed: (state) => { state.startDate = '2026-03-01' } })
    await expect(page.getByTestId('start-date')).toHaveValue('2026-03-01')
    await page.getByTestId('start-date').fill('2026-07-16')
    await page.getByTestId('info-submit').click()
    await expect(page.getByRole('alert')).toContainText('cannot be in the future')
    await page.getByTestId('start-date').fill('2026-02-01')
    await page.getByTestId('nickname').fill('Us two')
    await page.getByTestId('info-submit').click()
    await expect(page.getByTestId('info-saved')).toBeVisible()
    expect(lastCall(mock, 'PUT', /^couple$/)?.body).toEqual({ startDate: '2026-02-01', nickname: 'Us two' })
    await page.getByTestId('start-date').fill('')
    await page.getByTestId('info-submit').click()
    await expect(page.getByTestId('info-saved')).toBeVisible()
    expect(lastCall(mock, 'PUT', /^couple$/)?.body).toEqual({ startDate: null, nickname: 'Us two' })
  })

  test('lists the consequences and needs an explicit confirmation before ending', async ({ page }) => {
    const mock = await open(page, { path })
    await page.getByTestId('end-open').click()
    await expect(page.getByTestId('end-consequences').locator('li')).toHaveCount(4)
    await expect(page.getByTestId('end-confirm')).toBeDisabled()
    await page.getByTestId('end-cancel').click()
    expect(calls(mock, 'POST', /^couple\/end$/)).toHaveLength(0)
    await page.getByTestId('end-open').click()
    await page.getByTestId('end-understood').check()
    await page.getByTestId('end-confirm').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/couple$/)
    await expect(page.getByTestId('archived-banner')).toContainText('This space is archived')
    await expect(page.getByTestId('archived-export')).toHaveAttribute('href', '/api/accounts/me/export')
    await expect(page.getByTestId('archived-delete')).toBeVisible()
    expect(calls(mock, 'POST', /^couple\/end$/)).toHaveLength(1)
  })

  test('shows an error when ending fails', async ({ page }) => {
    await open(page, { path, seed: (state) => { state.forceError = { match: /couple\/end$/, status: 500 } } })
    await page.getByTestId('end-open').click()
    await page.getByTestId('end-understood').check()
    await page.getByTestId('end-confirm').click()
    await expect(page.getByTestId('end-error')).toBeVisible()
  })

  test('is read-only in an archived space', async ({ page }) => {
    await open(page, { path: '/spaces/s1/couple/notes', archived: true, seed: (state) => { seedNote(state, { body: 'Kept' }) } })
    await expect(page.getByTestId('archived-banner')).toBeVisible()
    await expect(page.getByTestId('note')).toContainText('Kept')
    await expect(page.getByTestId('add-note')).toHaveCount(0)
    await expect(page.getByTestId('edit-note')).toHaveCount(0)
    await page.goto('/spaces/s1/couple/timeline', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('add-entry')).toHaveCount(0)
    await page.goto('/spaces/s1/couple/settings', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('end-open')).toHaveCount(0)
    await expect(page.getByTestId('info-submit')).toHaveCount(0)
  })

  test('shows the archived message when a write is refused', async ({ page }) => {
    await open(page, { path: '/spaces/s1/couple/notes', seed: (state) => { state.forceError = { match: /^POST couple\/notes$/, status: 409, code: 'space_archived' } } })
    await page.getByTestId('add-note').click()
    await page.getByTestId('note-body').fill('Hi')
    await page.getByTestId('note-submit').click()
    await expect(page.getByTestId('note-error')).toContainText('archived and read-only')
  })
})

test.describe('couple notifications', () => {
  async function openNotifications(page: Page, locale?: 'nl') {
    await mockSignedIn(page)
    if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
    await mockNotifications(page, [
      makeNotification({ id: 'n1', type: 'couple.milestone_upcoming', spaceId: 's1', spaceName: 'Us two', payload: { spaceId: 's1', spaceName: 'Us two', label: '200 days', daysBefore: 1, date: '2026-07-16' } }),
      makeNotification({ id: 'n2', type: 'couple.timeline_added', spaceId: 's1', spaceName: 'Us two', payload: { spaceId: 's1', spaceName: 'Us two', title: 'Beach day' } }),
      makeNotification({ id: 'n3', type: 'couple.info_updated', spaceId: 's1', spaceName: 'Us two', payload: { spaceId: 's1', spaceName: 'Us two' } }),
      makeNotification({ id: 'n4', type: 'couple.ended', spaceId: 's1', spaceName: 'Us two', payload: { spaceId: 's1', spaceName: 'Us two' } }),
    ])
    await page.route('**/api/spaces/**', (route) => route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' }))
    await page.goto('/notifications', { waitUntil: 'networkidle' })
  }

  test('renders the sentences in English and links to the couple space', async ({ page }) => {
    await openNotifications(page)
    const items = page.getByTestId('notification-item')
    await expect(items.nth(0)).toContainText('Milestone “200 days” is tomorrow in Us two.')
    await expect(items.nth(1)).toContainText('A new moment was added in Us two: “Beach day”')
    await expect(items.nth(2)).toContainText('Your relationship details were updated in Us two.')
    await expect(items.nth(3)).toContainText('The couple space Us two was ended. It is now read-only.')
    await items.nth(1).locator('.notification__main').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/couple\/timeline$/)
  })

  test('renders the sentences in Dutch', async ({ page }) => {
    await openNotifications(page, 'nl')
    const items = page.getByTestId('notification-item')
    await expect(items.nth(0)).toContainText('Mijlpaal “200 days” is morgen in Us two.')
    await expect(items.nth(3)).toContainText('is beëindigd en is nu alleen-lezen')
  })
})
