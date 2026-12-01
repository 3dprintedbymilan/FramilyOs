import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, sam } from './mockFeed'
import { formerPollUser, mockPollsApi, newPollsMock, seedPoll } from './mockPolls'
import type { PollsMock, SeedPoll } from './mockPolls'
import { makeNotification, mockNotifications } from './mockNotifications'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  path?: string
  seed?: (mock: PollsMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<PollsMock> {
  const role = options.role ?? 'Member'
  const mock = newPollsMock(role)
  options.seed?.(mock)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'memories', 'polls'])])
  await mockPollsApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/polls', { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main summary, main label.choice, main .pick__label, main input:not([type=checkbox]):not([type=radio]):not([type=hidden]), main textarea, dialog[open] button, dialog[open] select, dialog[open] input:not([type=checkbox])'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
      .map((element) => ({ text: (element.textContent ?? element.getAttribute('aria-label') ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

const me = jamie.userId
const ids = { me, alex: alex.userId, sam: sam.userId }
const row = (page: Page, id: string) => page.getByTestId(`option-${id}`)
const votes = (page: Page, id: string) => row(page, id).getByTestId('option-figures')
const status = (page: Page) => page.getByTestId('live-status')

const lunch: SeedPoll = {
  id: 'p1',
  question: 'Where do we eat?',
  options: [
    { id: 'pizza', text: 'Pizza', voters: [ids.alex, ids.sam] },
    { id: 'sushi', text: 'Sushi' },
  ],
}

const lastCall = (mock: PollsMock, method: string, pattern: RegExp) => mock.calls.filter((call) => call.method === method && pattern.test(call.path)).at(-1)

test.describe('poll list', () => {
  test('shows open polls with result bars, my choice, closing time and voter count', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedPoll(mock, { ...lunch, closesAt: '2026-07-20T16:00:00Z', options: [{ id: 'pizza', text: 'Pizza', voters: [ids.alex, ids.sam] }, { id: 'sushi', text: 'Sushi', voters: [me] }] })
        seedPoll(mock, { id: 'old', question: 'Last year', closedAt: '2026-06-01T10:00:00Z' })
      },
    })
    await expect(page.getByRole('heading', { level: 2, name: 'Polls' })).toBeVisible()
    await expect(page.getByTestId('poll-card')).toHaveCount(1)
    const card = page.getByTestId('poll-card')
    await expect(card).toContainText('Where do we eat?')
    await expect(card.getByTestId('poll-voters')).toHaveText('3 voters')
    await expect(card.getByTestId('poll-closing')).toContainText(/Closes .*20 Jul 2026.*18:00/)
    await expect(row(page, 'pizza')).toHaveAttribute('data-percent', '67')
    await expect(votes(page, 'pizza')).toHaveText('2 votes · 67%')
    await expect(votes(page, 'sushi')).toHaveText('1 vote · 33%')
    await expect(row(page, 'sushi').getByTestId('my-choice')).toHaveText('Your choice')
    await expect(row(page, 'pizza').getByTestId('my-choice')).toHaveCount(0)
    await card.getByTestId('poll-link').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/polls\/p1$/)
  })

  test('switches between open and closed polls', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedPoll(mock, { id: 'a', question: 'Still open' })
        seedPoll(mock, { id: 'b', question: 'Manually closed', closedAt: '2026-07-01T10:00:00Z' })
        seedPoll(mock, { id: 'c', question: 'Timed out', closesAt: '2026-07-10T10:00:00Z' })
      },
    })
    await expect(page.getByTestId('poll-card')).toHaveCount(1)
    await expect(page.getByTestId('tab-open')).toHaveAttribute('aria-selected', 'true')
    await page.getByTestId('tab-closed').click()
    await expect(page).toHaveURL(/tab=closed/)
    await expect(page.getByTestId('poll-card')).toHaveCount(2)
    await expect(page.getByTestId('poll-card').first()).toContainText('Closed')
    await page.getByTestId('tab-closed').press('ArrowLeft')
    await expect(page.getByTestId('tab-open')).toHaveAttribute('aria-selected', 'true')
    await expect(page.getByTestId('poll-card')).toHaveCount(1)
  })

  test('shows an empty state per tab', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('polls-empty')).toContainText('No open polls')
    await page.getByTestId('tab-closed').click()
    await expect(page.getByTestId('polls-empty')).toContainText('No closed polls')
  })

  test('loads more polls', async ({ page }) => {
    const mock = await open(page, {
      seed: (m) => {
        for (let index = 0; index < 25; index += 1) seedPoll(m, { id: `bulk-${String(index).padStart(2, '0')}`, question: `Bulk ${index}` })
      },
    })
    await expect(page.getByTestId('poll-card')).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(page.getByTestId('poll-card')).toHaveCount(25)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
    expect(mock.calls.filter((call) => call.query.includes('cursor=')).length).toBe(1)
  })

  test('shows an error with retry when loading fails', async ({ page }) => {
    const mock = await open(page, { seed: (m) => { m.failNextList = 2 } })
    await expect(page.getByRole('alert')).toBeVisible()
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('polls-empty')).toBeVisible()
    expect(mock.failNextList).toBe(0)
  })

  test('shows the disabled module message', async ({ page }) => {
    await open(page, { modules: ['feed'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('has no horizontal scroll and big enough tap targets', async ({ page }) => {
    await open(page, { seed: (mock) => seedPoll(mock, { ...lunch, question: 'A very long question that goes on and on to see how the card wraps on a narrow phone screen' }) })
    await expect(page.getByTestId('poll-card')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('create a poll', () => {
  test('creates a text poll after fixing validation errors', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/new' })
    await page.getByTestId('submit-poll').click()
    await expect(page.getByTestId('error-question')).toHaveText('Enter a question.')
    await expect(page.getByRole('alert').filter({ hasText: 'Enter the option.' })).toHaveCount(2)
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)

    await page.locator('#poll-question').fill('Where do we eat?')
    await page.locator('#poll-option-0').fill('Pizza')
    await page.locator('#poll-option-1').fill(' pizza ')
    await page.getByTestId('submit-poll').click()
    await expect(page.getByRole('alert').filter({ hasText: 'already in the list' })).toHaveCount(1)
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)

    await page.locator('#poll-option-1').fill('Sushi')
    await page.getByTestId('add-option-row').click()
    await page.locator('#poll-option-2').fill('Tacos')
    await page.getByTestId('remove-option-2').click()
    await expect(page.locator('#poll-option-2')).toHaveCount(0)
    await page.locator('#poll-description').fill('Friday night')
    await page.getByTestId('kind-Multiple').check()
    await page.getByTestId('anonymous').check()
    await page.getByTestId('allow-add-options').check()
    await page.getByTestId('submit-poll').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/polls\/poll-/)
    await expect(page.getByTestId('poll-question')).toHaveText('Where do we eat?')
    const body = lastCall(mock, 'POST', /^polls$/)!.body
    expect(body).toEqual({
      question: 'Where do we eat?',
      description: 'Friday night',
      kind: 'Multiple',
      optionType: 'Text',
      options: [{ text: 'Pizza' }, { text: 'Sushi' }],
      allowAddOptions: true,
      anonymous: true,
    })
    await expect(page.getByTestId('poll-anonymous')).toBeVisible()
  })

  test('creates a date poll with a closing time in the browser time zone', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/new' })
    await page.locator('#poll-question').fill('Which day?')
    await page.getByTestId('type-Date').check()
    await expect(page.locator('#poll-option-0')).toHaveAttribute('type', 'date')
    await page.locator('#poll-option-0').fill('2026-07-01')
    await page.locator('#poll-option-1').fill('2026-08-01')
    await page.locator('#poll-closes-at').fill('2026-07-10T09:00')
    await page.getByTestId('submit-poll').click()
    await expect(page.locator('#poll-option-0-error')).toHaveText('Dates cannot be in the past.')
    await expect(page.getByTestId('error-closes-at')).toHaveText('The closing time must be in the future.')

    await page.locator('#poll-option-0').fill('2026-08-02')
    await page.locator('#poll-closes-at').fill('2026-07-20T18:00')
    await page.getByTestId('submit-poll').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/polls\/poll-/)
    const body = lastCall(mock, 'POST', /^polls$/)!.body as Record<string, unknown>
    expect(body.optionType).toBe('Date')
    expect(body.options).toEqual([{ date: '2026-08-02' }, { date: '2026-08-01' }])
    expect(body.closesAt).toBe('2026-07-20T16:00:00.000Z')
    await expect(page.getByTestId('option-label').first()).toContainText(/2 August 2026/)
    await expect(page.getByTestId('poll-closing')).toContainText(/Closes .*20 Jul 2026.*18:00/)
  })

  test('rejects duplicate dates and a changed type clears the options', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/new' })
    await page.locator('#poll-option-0').fill('Pizza')
    await page.getByTestId('type-Date').check()
    await expect(page.locator('#poll-option-0')).toHaveValue('')
    await page.locator('#poll-question').fill('Which day?')
    await page.locator('#poll-option-0').fill('2026-08-01')
    await page.locator('#poll-option-1').fill('2026-08-01')
    await page.getByTestId('submit-poll').click()
    await expect(page.getByRole('alert').filter({ hasText: 'date is already in the list' })).toHaveCount(1)
  })

  test('limits the number of options to 12 and keeps at least 2', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/new' })
    await expect(page.getByTestId('remove-option-0')).toHaveCount(0)
    for (let index = 0; index < 10; index += 1) await page.getByTestId('add-option-row').click()
    await expect(page.locator('[id^="poll-option-"][type="text"]')).toHaveCount(12)
    await expect(page.getByTestId('add-option-row')).toBeDisabled()
    await expect(page.getByTestId('remove-option-0')).toBeVisible()
  })

  test('shows server validation messages', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/new' })
    mock.forceError = { match: /^POST polls$/, status: 400, code: 'validation_failed', errors: { Question: ['The server does not like this question.'] } }
    await page.locator('#poll-question').fill('Why?')
    await page.locator('#poll-option-0').fill('A')
    await page.locator('#poll-option-1').fill('B')
    await page.getByTestId('submit-poll').click()
    await expect(page.getByTestId('error-question')).toHaveText('The server does not like this question.')
    mock.forceError = { match: /^POST polls$/, status: 500 }
    await page.getByTestId('submit-poll').click()
    await expect(page.getByTestId('form-error')).toHaveText('Could not save the poll. Please try again.')
  })

  test('is mobile friendly', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/new' })
    await expect(page.getByTestId('poll-form')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    for (const handle of await page.locator('.choice, .pick__label').all()) {
      const box = await handle.boundingBox()
      expect(box!.height).toBeGreaterThanOrEqual(43.5)
    }
  })
})

test.describe('voting', () => {
  test('votes on a single choice poll, changes and clears the vote with immediate results', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => { seedPoll(m, lunch); m.voteDelay = 1200 } })
    await expect(page.getByTestId('vote-pizza')).toHaveAttribute('type', 'radio')
    await expect(page.getByRole('group', { name: 'Choose one option' })).toBeVisible()
    await expect(votes(page, 'pizza')).toHaveText('2 votes · 100%')

    await page.getByTestId('vote-sushi').check()
    // optimistic: updated long before the delayed response
    await expect(votes(page, 'sushi')).toHaveText('1 vote · 33%', { timeout: 500 })
    await expect(votes(page, 'pizza')).toHaveText('2 votes · 67%', { timeout: 500 })
    await expect(status(page)).toContainText('Your vote was saved. Results: Pizza: 2 votes, 67%; Sushi: 1 vote, 33%.', { timeout: 500 })
    await expect(row(page, 'sushi').getByTestId('my-choice')).toBeVisible()
    await expect.poll(() => mock.calls.filter((call) => call.method === 'PUT').length).toBe(1)
    expect(lastCall(mock, 'PUT', /vote$/)!.body).toEqual({ optionIds: ['sushi'] })

    mock.voteDelay = 0
    await page.getByTestId('vote-pizza').check()
    await expect(votes(page, 'pizza')).toHaveText('3 votes · 100%')
    await expect(votes(page, 'sushi')).toHaveText('0 votes · 0%')
    await expect(page.getByTestId('poll-voters')).toHaveText('3 voters')
    await expect(row(page, 'pizza').getByTestId('my-choice')).toBeVisible()
    await expect(row(page, 'sushi').getByTestId('my-choice')).toHaveCount(0)

    await page.getByTestId('clear-vote').click()
    await expect(votes(page, 'pizza')).toHaveText('2 votes · 100%')
    await expect(page.getByTestId('clear-vote')).toHaveCount(0)
    await expect(status(page)).toContainText('Your vote was removed.')
    expect(mock.calls.some((call) => call.method === 'DELETE' && /vote$/.test(call.path))).toBe(true)
  })

  test('votes on a multiple choice poll', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/polls/pm',
      seed: (m) => seedPoll(m, {
        id: 'pm',
        kind: 'Multiple',
        question: 'Toppings',
        options: [{ id: 'a', text: 'Ham', voters: [ids.alex, ids.sam] }, { id: 'b', text: 'Olives', voters: [ids.alex] }, { id: 'c', text: 'Corn' }],
      }),
    })
    await expect(page.getByTestId('vote-a')).toHaveAttribute('type', 'checkbox')
    await expect(page.getByRole('group', { name: 'Choose one or more options' })).toBeVisible()
    await expect(votes(page, 'a')).toHaveText('2 votes · 100%')
    await expect(votes(page, 'b')).toHaveText('1 vote · 50%')

    await page.getByTestId('vote-a').check()
    await page.getByTestId('vote-c').check()
    await expect(votes(page, 'a')).toHaveText('3 votes · 100%')
    await expect(votes(page, 'c')).toHaveText('1 vote · 33%')
    await expect(page.getByTestId('poll-voters')).toHaveText('3 voters')
    expect(lastCall(mock, 'PUT', /vote$/)!.body).toEqual({ optionIds: ['a', 'c'] })

    await page.getByTestId('vote-a').uncheck()
    await expect(votes(page, 'a')).toHaveText('2 votes · 67%')
    await page.getByTestId('vote-c').uncheck()
    await expect(page.getByTestId('poll-voters')).toHaveText('2 voters')
    await expect(page.getByTestId('clear-vote')).toHaveCount(0)
    expect(mock.calls.some((call) => call.method === 'DELETE' && /vote$/.test(call.path))).toBe(true)
  })

  test('rolls back when saving the vote fails', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => { seedPoll(m, lunch); m.failNextVote = 1; m.voteDelay = 400 } })
    await page.getByTestId('vote-sushi').click()
    await expect(votes(page, 'sushi')).toHaveText('1 vote · 33%', { timeout: 300 })
    await expect(page.getByTestId('poll-error')).toHaveText('Your vote could not be saved. Please try again.')
    await expect(votes(page, 'sushi')).toHaveText('0 votes · 0%')
    await expect(votes(page, 'pizza')).toHaveText('2 votes · 100%')
    await expect(page.getByTestId('vote-sushi')).not.toBeChecked()
    await expect(status(page)).toContainText('could not be saved')
  })

  test('refreshes to the closed state when the poll closed meanwhile', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => { seedPoll(m, lunch) } })
    mock.polls[0]!.closedAt = '2026-07-15T09:00:00Z'
    await page.getByTestId('vote-sushi').click()
    await expect(page.getByTestId('poll-closed-note')).toBeVisible()
    await expect(page.getByTestId('poll-error')).toHaveText('This poll is closed, so it cannot be changed anymore.')
    await expect(page.getByTestId('vote-sushi')).toHaveCount(0)
  })

  test('explains an option that no longer exists', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => { seedPoll(m, lunch) } })
    mock.forceError = { match: /^PUT polls\/p1\/vote$/, status: 400, code: 'invalid_option' }
    await page.getByTestId('vote-sushi').click()
    await expect(page.getByTestId('poll-error')).toHaveText('That option no longer exists. The poll was refreshed.')
    await expect(votes(page, 'sushi')).toHaveText('0 votes · 0%')
  })

  test('lists voters for open polls, with former members and the viewer', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { ...lunch, options: [{ id: 'pizza', text: 'Pizza', voters: [ids.alex, me, formerPollUser] }, { id: 'sushi', text: 'Sushi' }] }),
    })
    await expect(page.getByTestId('voters-sushi')).toHaveCount(0)
    const voters = page.getByTestId('voters-pizza')
    await voters.locator('summary').click()
    await expect(voters.getByTestId('voter')).toHaveCount(3)
    await expect(voters).toContainText('Alex')
    await expect(voters).toContainText('You')
    await expect(voters).toContainText('Former member')
  })

  test('anonymous polls show results but no voters', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { ...lunch, anonymous: true }),
    })
    await expect(votes(page, 'pizza')).toHaveText('2 votes · 100%')
    await expect(page.getByTestId('poll-anonymous-note')).toContainText('anonymous')
    await expect(page.locator('[data-testid^="voters-"]')).toHaveCount(0)
    await page.getByTestId('vote-sushi').check()
    await expect(votes(page, 'sushi')).toHaveText('1 vote · 33%')
    await expect(page.locator('[data-testid^="voters-"]')).toHaveCount(0)
  })

  test('is mobile friendly', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { ...lunch, question: 'A very long question that goes on and on to see how the detail wraps on a narrow phone screen', options: [{ id: 'pizza', text: 'An extremely long option text without any spaces: Supercalifragilisticexpialidocious_and_more', voters: [ids.alex] }, { id: 'sushi', text: 'Sushi' }], allowAddOptions: true }),
    })
    await expect(page.getByTestId('poll-detail')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('closed polls', () => {
  test('are read only and highlight the winner', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { ...lunch, closedAt: '2026-07-14T10:00:00Z', options: [{ id: 'pizza', text: 'Pizza', voters: [ids.alex, ids.sam] }, { id: 'sushi', text: 'Sushi', voters: [me] }] }),
    })
    await expect(page.getByTestId('poll-closed-note')).toContainText('closed')
    await expect(page.locator('[data-testid^="vote-"]')).toHaveCount(0)
    await expect(page.getByTestId('poll-status')).toHaveText('Closed')
    await expect(page.getByTestId('poll-closing')).toContainText(/Closed .*14 Jul 2026/)
    await expect(row(page, 'pizza').getByTestId('winner-badge')).toHaveText('Winner')
    await expect(row(page, 'sushi').getByTestId('winner-badge')).toHaveCount(0)
    await expect(row(page, 'sushi').getByTestId('my-choice')).toBeVisible()
    await expect(page.getByTestId('add-option-card')).toHaveCount(0)
    await expect(page.locator('[data-testid^="remove-"]')).toHaveCount(0)
  })

  test('mark every option with the top score when there is a tie, and nobody when there are no votes', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/tie',
      seed: (m) => {
        seedPoll(m, { id: 'tie', closedAt: '2026-07-14T10:00:00Z', options: [{ id: 'a', text: 'A', voters: [ids.alex] }, { id: 'b', text: 'B', voters: [ids.sam] }, { id: 'c', text: 'C' }] })
        seedPoll(m, { id: 'none', closedAt: '2026-07-14T10:00:00Z' })
      },
    })
    await expect(page.getByTestId('winner-badge')).toHaveCount(2)
    await expect(page.getByTestId('winner-badge').first()).toHaveText('Joint winner')
    await expect(row(page, 'c').getByTestId('winner-badge')).toHaveCount(0)
    await page.goto('/spaces/s1/polls/none', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('poll-closed-note')).toBeVisible()
    await expect(page.getByTestId('winner-badge')).toHaveCount(0)
  })

  test('closed by time shows the closing moment and is read only', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { ...lunch, closesAt: '2026-07-10T08:30:00Z' }),
    })
    await expect(page.getByTestId('poll-closed-note')).toBeVisible()
    await expect(page.getByTestId('poll-closing')).toContainText(/Closed .*10 Jul 2026.*10:30/)
    await expect(page.locator('[data-testid^="vote-"]')).toHaveCount(0)
  })

  test('a date poll shows formatted dates', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/dates',
      seed: (m) => seedPoll(m, { id: 'dates', optionType: 'Date', closedAt: '2026-07-14T10:00:00Z', options: [{ id: 'd1', date: '2026-08-01', voters: [ids.alex] }, { id: 'd2', date: '2026-08-02' }] }),
    })
    await expect(row(page, 'd1').getByTestId('option-label')).toContainText(/Sat.* 1 August 2026/)
    await expect(row(page, 'd2').getByTestId('option-label')).toContainText(/Sun.* 2 August 2026/)
  })
})

test.describe('manager actions', () => {
  test('are hidden for members who did not create the poll', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    await expect(page.getByTestId('poll-detail')).toBeVisible()
    await expect(page.getByTestId('manager-actions')).toHaveCount(0)
    await expect(page.locator('[data-testid^="remove-"]')).toHaveCount(0)
  })

  test('are shown to the creator and to admins', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, { ...lunch, createdBy: me }) })
    await expect(page.getByTestId('manager-actions')).toBeVisible()
    await expect(page.getByTestId('poll-detail')).toContainText('Started by You')
  })

  test('close and reopen need a confirmation', async ({ page }) => {
    const mock = await open(page, { role: 'Admin', path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    await page.getByTestId('close-poll').click()
    await expect(page.getByRole('dialog')).toContainText('Close this poll?')
    await page.getByTestId('cancel-confirm').click()
    expect(mock.calls.some((call) => call.path.endsWith('/close'))).toBe(false)
    await expect(page.locator('[data-testid^="vote-"]').first()).toBeVisible()

    await page.getByTestId('close-poll').click()
    await page.getByTestId('confirm-action').click()
    await expect(page.getByTestId('poll-closed-note')).toBeVisible()
    await expect(page.locator('[data-testid^="vote-"]')).toHaveCount(0)
    await expect(row(page, 'pizza').getByTestId('winner-badge')).toBeVisible()
    expect(mock.polls[0]!.closedAt).not.toBeNull()

    await page.getByTestId('reopen-poll').click()
    await expect(page.getByRole('dialog')).toContainText('Reopen this poll?')
    await page.getByTestId('confirm-action').click()
    await expect(page.getByTestId('poll-closed-note')).toHaveCount(0)
    await expect(page.getByTestId('vote-pizza')).toBeVisible()
    expect(mock.polls[0]!.closedAt).toBeNull()
  })

  test('reopening a poll that closed by time clears the closing time', async ({ page }) => {
    const mock = await open(page, { role: 'Owner', path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, { ...lunch, closesAt: '2026-07-10T08:30:00Z' }) })
    await page.getByTestId('reopen-poll').click()
    await page.getByTestId('confirm-action').click()
    await expect(page.getByTestId('vote-pizza')).toBeVisible()
    await expect(page.getByTestId('poll-closing')).toHaveCount(0)
    expect(mock.polls[0]!.closesAt).toBeNull()
  })

  test('delete needs a confirmation and returns to the list', async ({ page }) => {
    const mock = await open(page, { role: 'Owner', path: '/spaces/s1/polls/p1', seed: (m) => { seedPoll(m, lunch); seedPoll(m, { id: 'p2', question: 'Another one' }) } })
    await page.getByTestId('delete-poll').click()
    await expect(page.getByRole('dialog')).toContainText('Delete this poll?')
    await page.getByTestId('cancel-confirm').click()
    expect(mock.polls).toHaveLength(2)
    await page.getByTestId('delete-poll').click()
    await page.getByTestId('confirm-action').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/polls$/)
    await expect(page.getByTestId('poll-card')).toHaveCount(1)
    await expect(page.getByTestId('poll-card')).toContainText('Another one')
    expect(mock.polls.map((poll) => poll.id)).toEqual(['p2'])
  })

  test('a failed action keeps the dialog open with a message', async ({ page }) => {
    const mock = await open(page, { role: 'Owner', path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    mock.forceError = { match: /^DELETE polls\/p1$/, status: 500 }
    await page.getByTestId('delete-poll').click()
    await page.getByTestId('confirm-action').click()
    await expect(page.getByTestId('confirm-error')).toHaveText('That did not work. Please try again.')
    await expect(page.getByRole('dialog')).toBeVisible()
  })

  test('edits the question, description, closing time and add-options setting', async ({ page }) => {
    const mock = await open(page, { role: 'Owner', path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    await page.getByTestId('edit-poll').click()
    await page.locator('#edit-question').fill('')
    await page.getByTestId('save-edit').click()
    await expect(page.getByTestId('edit-error-question')).toHaveText('Enter a question.')
    await page.locator('#edit-question').fill('Dinner tonight?')
    await page.locator('#edit-description').fill('Be quick')
    await page.locator('#edit-closes-at').fill('2026-07-10T09:00')
    await page.getByTestId('save-edit').click()
    await expect(page.locator('#edit-closes-at-error')).toHaveText('The closing time must be in the future.')
    await page.locator('#edit-closes-at').fill('2026-07-20T18:00')
    await page.getByTestId('edit-allow-add').check()
    await page.getByTestId('save-edit').click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(page.getByTestId('poll-question')).toHaveText('Dinner tonight?')
    await expect(page.getByTestId('poll-description')).toHaveText('Be quick')
    await expect(page.getByTestId('poll-closing')).toContainText('20 Jul 2026')
    expect(lastCall(mock, 'PUT', /^polls\/p1$/)!.body).toEqual({ question: 'Dinner tonight?', description: 'Be quick', closesAt: '2026-07-20T16:00:00.000Z', allowAddOptions: true })
    await expect(page.getByTestId('add-option-card')).toBeVisible()
  })

  test('manager dialogs are mobile friendly', async ({ page }) => {
    await open(page, { role: 'Owner', path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    await page.getByTestId('edit-poll').click()
    await expect(page.getByRole('dialog')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('options', () => {
  test('members can add an option when the poll allows it', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, { ...lunch, allowAddOptions: true }) })
    await page.getByTestId('add-option-submit').click()
    await expect(page.getByTestId('add-option-error')).toHaveText('Enter the option.')
    await page.getByTestId('add-option-input').fill(' pizza ')
    await page.getByTestId('add-option-submit').click()
    await expect(page.getByTestId('add-option-error')).toHaveText('This option is already in the list.')
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)
    await page.getByTestId('add-option-input').fill('Tacos')
    await page.getByTestId('add-option-submit').click()
    await expect(page.locator('[data-testid^="option-"][data-votes]')).toHaveCount(3)
    await expect(page.getByTestId('add-option-input')).toHaveValue('')
    expect(lastCall(mock, 'POST', /options$/)!.body).toEqual({ text: 'Tacos' })
    await page.getByLabel('Tacos').check()
    await expect(page.getByTestId('poll-voters')).toHaveText('3 voters')
  })

  test('members cannot add options when the poll does not allow it, managers can', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    await expect(page.getByTestId('poll-detail')).toBeVisible()
    await expect(page.getByTestId('add-option-card')).toHaveCount(0)
  })

  test('managers can add options even when members cannot', async ({ page }) => {
    await open(page, { role: 'Admin', path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, lunch) })
    await expect(page.getByTestId('add-option-card')).toBeVisible()
  })

  test('adds a date to a date poll and rejects past dates', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/polls/dates',
      seed: (m) => seedPoll(m, { id: 'dates', optionType: 'Date', allowAddOptions: true, options: [{ id: 'd1', date: '2026-08-01' }, { id: 'd2', date: '2026-08-02' }] }),
    })
    await expect(page.getByTestId('add-option-input')).toHaveAttribute('type', 'date')
    await page.getByTestId('add-option-input').fill('2026-07-01')
    await page.getByTestId('add-option-submit').click()
    await expect(page.getByTestId('add-option-error')).toHaveText('Dates cannot be in the past.')
    await page.getByTestId('add-option-input').fill('2026-08-01')
    await page.getByTestId('add-option-submit').click()
    await expect(page.getByTestId('add-option-error')).toHaveText('This date is already in the list.')
    await page.getByTestId('add-option-input').fill('2026-08-03')
    await page.getByTestId('add-option-submit').click()
    await expect(page.locator('[data-testid^="option-"][data-votes]')).toHaveCount(3)
    expect(lastCall(mock, 'POST', /options$/)!.body).toEqual({ date: '2026-08-03' })
  })

  test('stops offering options at the maximum of 12', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { id: 'p1', allowAddOptions: true, options: Array.from({ length: 11 }, (_, index) => ({ id: `o${index}`, text: `Option ${index}` })) }),
    })
    await page.getByTestId('add-option-input').fill('The twelfth')
    await page.getByTestId('add-option-submit').click()
    await expect(page.locator('[data-testid^="option-"][data-votes]')).toHaveCount(12)
    await expect(page.getByTestId('add-option-card')).toHaveCount(0)
    await expect(page.getByTestId('max-options-note')).toContainText('maximum of 12')
  })

  test('explains the too_many_options and poll_closed errors', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/polls/p1', seed: (m) => seedPoll(m, { ...lunch, allowAddOptions: true }) })
    mock.forceError = { match: /^POST polls\/p1\/options$/, status: 409, code: 'too_many_options' }
    await page.getByTestId('add-option-input').fill('One more')
    await page.getByTestId('add-option-submit').click()
    await expect(page.getByTestId('add-option-error')).toHaveText('This poll already has the maximum of 12 options.')
    mock.forceError = null
    mock.polls[0]!.closedAt = '2026-07-15T09:00:00Z'
    await page.getByTestId('add-option-submit').click()
    await expect(page.getByTestId('poll-closed-note')).toBeVisible()
  })

  test('removes only options without votes and keeps at least two', async ({ page }) => {
    const mock = await open(page, {
      role: 'Admin',
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { id: 'p1', options: [{ id: 'a', text: 'Voted', voters: [ids.alex] }, { id: 'b', text: 'Empty one' }, { id: 'c', text: 'Empty two' }] }),
    })
    await expect(page.getByTestId('remove-a')).toHaveCount(0)
    await expect(page.getByTestId('remove-b')).toBeVisible()
    await page.getByTestId('remove-b').click()
    await expect(page.locator('[data-testid^="option-"][data-votes]')).toHaveCount(2)
    expect(mock.calls.some((call) => call.method === 'DELETE' && call.path === 'polls/p1/options/b')).toBe(true)
    await expect(page.locator('[data-testid^="remove-"]')).toHaveCount(0)
  })

  test('explains option_has_votes and min_options when the state changed meanwhile', async ({ page }) => {
    const mock = await open(page, {
      role: 'Admin',
      path: '/spaces/s1/polls/p1',
      seed: (m) => seedPoll(m, { id: 'p1', options: [{ id: 'a', text: 'A' }, { id: 'b', text: 'B' }, { id: 'c', text: 'C' }] }),
    })
    mock.forceError = { match: /^DELETE polls\/p1\/options\/b$/, status: 409, code: 'option_has_votes' }
    await page.getByTestId('remove-b').click()
    await expect(page.getByTestId('poll-error')).toHaveText('This option already has votes, so it cannot be removed.')
    mock.forceError = { match: /^DELETE polls\/p1\/options\/c$/, status: 409, code: 'min_options' }
    await page.getByTestId('remove-c').click()
    await expect(page.getByTestId('poll-error')).toHaveText('A poll needs at least 2 options.')
  })
})

test.describe('states and languages', () => {
  test('shows not found for an unknown poll', async ({ page }) => {
    await open(page, { path: '/spaces/s1/polls/nope' })
    await expect(page.getByTestId('poll-not-found')).toBeVisible()
  })

  test('speaks Dutch with localized numbers and dates', async ({ page }) => {
    await open(page, {
      locale: 'nl',
      path: '/spaces/s1/polls/dates',
      seed: (m) => seedPoll(m, { id: 'dates', question: 'Welke dag?', optionType: 'Date', options: [{ id: 'd1', date: '2026-08-01', voters: [ids.alex, ids.sam] }, { id: 'd2', date: '2026-08-02', voters: [me] }], closesAt: '2026-07-20T16:00:00Z' }),
    })
    await expect(page.getByRole('group', { name: 'Kies één optie' })).toBeVisible()
    await expect(row(page, 'd1').getByTestId('option-label')).toContainText(/1 augustus 2026/)
    await expect(votes(page, 'd1')).toHaveText('2 stemmen · 67%')
    await expect(votes(page, 'd2')).toHaveText('1 stem · 33%')
    await expect(row(page, 'd2').getByTestId('my-choice')).toHaveText('Jouw keuze')
    await expect(page.getByTestId('poll-voters')).toHaveText('3 stemmers')
    await expect(page.getByTestId('poll-closing')).toContainText(/Sluit .*20 jul.* 2026.*18:00/)
    await page.getByTestId('vote-d1').check()
    await expect(status(page)).toContainText('Je stem is opgeslagen.')
    await page.goto('/spaces/s1/polls', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('new-poll')).toHaveText('Nieuwe poll')
    await expect(page.getByTestId('tab-closed')).toHaveText('Gesloten')
    await page.goto('/spaces/s1/polls/new', { waitUntil: 'networkidle' })
    await page.getByTestId('submit-poll').click()
    await expect(page.getByTestId('error-question')).toHaveText('Vul een vraag in.')
  })
})

test.describe('notifications', () => {
  const payload = { pollId: 'p9', question: 'Where do we eat?', spaceName: 'Beach house', createdBy: 'Alex' }

  async function openNotifications(page: Page, locale?: 'nl') {
    await mockSignedIn(page)
    if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
    await mockNotifications(page, [makeNotification({ id: 'n-poll', type: 'poll.created', spaceId: 's1', spaceName: 'Beach house', payload })])
    await page.route('**/api/spaces/**', (route) => route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' }))
    await page.goto('/notifications', { waitUntil: 'networkidle' })
  }

  test('renders poll.created in English and links to the poll', async ({ page }) => {
    await openNotifications(page)
    const item = page.getByTestId('notification-item')
    await expect(item).toContainText('Alex started a poll in Beach house: “Where do we eat?”')
    await item.locator('.notification__main').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/polls\/p9$/)
  })

  test('renders poll.created in Dutch', async ({ page }) => {
    await openNotifications(page, 'nl')
    await expect(page.getByTestId('notification-item')).toContainText('Alex startte een poll in Beach house: “Where do we eat?”')
  })
})
