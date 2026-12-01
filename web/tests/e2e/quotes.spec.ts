import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, sam } from './mockFeed'
import { formerQuoteUser, mockQuotesApi, newQuotesMock, seedQuote } from './mockQuotes'
import type { QuotesMock, SeedQuote } from './mockQuotes'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  seed?: (mock: QuotesMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<QuotesMock> {
  const role = options.role ?? 'Member'
  const mock = newQuotesMock(role)
  options.seed?.(mock)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'memories', 'quotes'])])
  await mockQuotesApi(page, mock)
  await page.goto('/spaces/s1/quotes', { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main input:not([type=checkbox]):not([type=hidden]), main textarea, dialog[open] button, dialog[open] select, dialog[open] input, dialog[open] textarea'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
      .map((element) => ({ text: (element.textContent ?? element.getAttribute('aria-label') ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

const me = jamie.userId

const set: SeedQuote[] = [
  { id: 'q1', text: 'Never trust a duck', attributedToUserId: alex.userId, saidOn: '2026-07-01', context: 'At the lake' },
  { id: 'q2', text: 'I am not a morning person', attributedToName: 'Grandma', saidOn: '2026-06-01' },
  { id: 'q3', text: 'Pizza is a vegetable', attributedToUserId: sam.userId, saidOn: null },
  { id: 'q4', text: 'Remember the old days', attributedToUserId: formerQuoteUser, saidOn: '2026-05-01' },
]

const seedSet = (mock: QuotesMock) => set.forEach((quote) => seedQuote(mock, quote))
const cards = (page: Page) => page.getByTestId('quote-card')
const card = (page: Page, text: string) => cards(page).filter({ hasText: text })
const searches = (mock: QuotesMock) => mock.calls.filter((call) => call.method === 'GET' && call.path === 'quotes' && call.query.includes('search='))
const lastCall = (mock: QuotesMock, method: string, pattern: RegExp) => mock.calls.filter((call) => call.method === method && pattern.test(call.path)).at(-1)

test.describe('quote list', () => {
  test('lists quotes by date with attribution, date and context', async ({ page }) => {
    await open(page, { seed: seedSet })
    await expect(page.getByRole('heading', { level: 2, name: 'Quotes' })).toBeVisible()
    await expect(cards(page)).toHaveCount(4)
    await expect(cards(page).locator('[data-testid="quote-text"]')).toHaveText(['Never trust a duck', 'I am not a morning person', 'Remember the old days', 'Pizza is a vegetable'])
    await expect(card(page, 'duck').getByTestId('quote-speaker')).toHaveText('Alex')
    await expect(card(page, 'duck').getByTestId('quote-date')).toHaveText('1 Jul 2026')
    await expect(card(page, 'duck').getByTestId('quote-context')).toHaveText('At the lake')
    await expect(card(page, 'morning').getByTestId('quote-speaker')).toHaveText('Grandma')
    await expect(card(page, 'old days').getByTestId('quote-speaker')).toHaveText('Former member')
    await expect(card(page, 'Pizza').getByTestId('quote-date')).toHaveCount(0)
  })

  test('shows an empty state', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('quotes-empty')).toContainText('No quotes yet')
    await expect(page.getByTestId('random-empty')).toBeVisible()
  })

  test('loads more quotes', async ({ page }) => {
    await open(page, { seed: (m) => { for (let index = 0; index < 25; index += 1) seedQuote(m, { id: `bulk-${index}`, text: `Bulk ${index}`, saidOn: `2026-06-${String(index + 1).padStart(2, '0')}` }) } })
    await expect(cards(page)).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(cards(page)).toHaveCount(25)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
  })

  test('shows an error with retry', async ({ page }) => {
    await open(page, { seed: (m) => { seedSet(m); m.failNextList = 2 } })
    await expect(page.getByRole('alert').filter({ hasText: 'Something went wrong' })).toBeVisible()
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(cards(page)).toHaveCount(4)
  })

  test('shows the disabled module message', async ({ page }) => {
    await open(page, { modules: ['feed'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('has no horizontal scroll and big enough tap targets', async ({ page }) => {
    await open(page, { role: 'Owner', seed: (m) => { seedSet(m); seedQuote(m, { text: 'A'.repeat(300), context: 'Supercalifragilisticexpialidocious'.repeat(5) }) } })
    await expect(cards(page).first()).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('add and edit', () => {
  test('adds a quote attributed to a member', async ({ page }) => {
    const mock = await open(page, { seed: seedSet })
    await page.getByTestId('add-quote').click()
    await expect(page.getByRole('dialog')).toContainText('Add a quote')
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('error-text')).toHaveText('Enter the quote.')
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)
    await page.locator('#quote-text').fill('We should have brought snacks')
    await page.locator('#quote-attribution').selectOption(sam.userId)
    await page.locator('#quote-said-on').fill('2026-07-10')
    await page.locator('#quote-context').fill('Hike')
    await page.getByTestId('submit-quote').click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(cards(page)).toHaveCount(5)
    await expect(cards(page).first()).toContainText('We should have brought snacks')
    await expect(cards(page).first().getByTestId('quote-speaker')).toHaveText('Sam')
    expect(lastCall(mock, 'POST', /^quotes$/)!.body).toEqual({ text: 'We should have brought snacks', attributedToUserId: sam.userId, saidOn: '2026-07-10', context: 'Hike' })
  })

  test('adds a quote attributed to a free-text name and validates it', async ({ page }) => {
    const mock = await open(page)
    await page.getByTestId('add-quote').click()
    await expect(page.locator('#quote-name')).toHaveCount(0)
    await page.locator('#quote-text').fill('  Spaghetti is just long pasta  ')
    await page.locator('#quote-attribution').selectOption({ label: 'Someone else…' })
    await page.locator('#quote-said-on').fill('2026-07-20')
    await page.locator('#quote-context').fill('x'.repeat(300))
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('error-name')).toHaveText('Enter a name.')
    await expect(page.getByTestId('error-said-on')).toHaveText('The date cannot be in the future.')
    await page.locator('#quote-said-on').fill('1800-01-01')
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('error-said-on')).toHaveText('The date cannot be before 1900.')
    await page.locator('#quote-name').fill('Uncle Bob')
    await page.locator('#quote-said-on').fill('')
    await page.locator('#quote-context').fill('')
    await page.getByTestId('submit-quote').click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(cards(page)).toHaveCount(1)
    await expect(cards(page).getByTestId('quote-speaker')).toHaveText('Uncle Bob')
    expect(lastCall(mock, 'POST', /^quotes$/)!.body).toEqual({ text: 'Spaghetti is just long pasta', attributedToName: 'Uncle Bob' })
    await expect(page.getByTestId('random-card')).toContainText('Spaghetti is just long pasta')
  })

  test('offers the viewer as a member and allows no attribution', async ({ page }) => {
    const mock = await open(page)
    await page.getByTestId('add-quote').click()
    await expect(page.locator('#quote-attribution option')).toHaveText(['Nobody in particular', 'Jamie (you)', 'Alex', 'Sam', 'Someone else…'])
    await page.locator('#quote-text').fill('Just a thought')
    await page.getByTestId('submit-quote').click()
    await expect(cards(page).getByTestId('quote-speaker')).toHaveText('Unknown')
    expect(lastCall(mock, 'POST', /^quotes$/)!.body).toEqual({ text: 'Just a thought' })
  })

  test('shows server errors in the form', async ({ page }) => {
    const mock = await open(page)
    mock.forceError = { match: /^POST quotes$/, status: 400, code: 'validation_failed', errors: { Text: ['The server rejects this text.'] } }
    await page.getByTestId('add-quote').click()
    await page.locator('#quote-text').fill('Hello')
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('error-text')).toHaveText('The server rejects this text.')
    mock.forceError = { match: /^POST quotes$/, status: 500 }
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('form-error')).toHaveText('Could not save the quote. Please try again.')
    await expect(page.getByRole('dialog')).toBeVisible()
  })

  test('edits a quote the viewer created', async ({ page }) => {
    const mock = await open(page, { seed: (m) => seedQuote(m, { id: 'mine', text: 'Old words', createdBy: me, attributedToName: 'Grandma' }) })
    await card(page, 'Old words').getByTestId('edit-quote').click()
    await expect(page.getByRole('dialog')).toContainText('Edit quote')
    await expect(page.locator('#quote-text')).toHaveValue('Old words')
    await expect(page.locator('#quote-attribution')).toHaveValue('__other__')
    await expect(page.locator('#quote-name')).toHaveValue('Grandma')
    await page.locator('#quote-text').fill('New words')
    await page.locator('#quote-attribution').selectOption(alex.userId)
    await page.getByTestId('submit-quote').click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
    await expect(card(page, 'New words').getByTestId('quote-speaker')).toHaveText('Alex')
    expect(lastCall(mock, 'PUT', /^quotes\/mine$/)!.body).toEqual({ text: 'New words', attributedToUserId: alex.userId })
  })

  test('the add dialog is mobile friendly', async ({ page }) => {
    await open(page)
    await page.getByTestId('add-quote').click()
    await page.locator('#quote-attribution').selectOption('__other__')
    await expect(page.getByRole('dialog')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    const box = (await page.getByRole('dialog').boundingBox())!
    const viewport = page.viewportSize()!
    expect(box.x).toBeGreaterThanOrEqual(0)
    expect(box.x + box.width).toBeLessThanOrEqual(viewport.width)
  })
})

test.describe('permissions', () => {
  test('members only manage their own quotes', async ({ page }) => {
    await open(page, { seed: (m) => { seedQuote(m, { id: 'a', text: 'By Alex', createdBy: alex.userId }); seedQuote(m, { id: 'j', text: 'By me', createdBy: me }) } })
    await expect(card(page, 'By me').getByTestId('edit-quote')).toBeVisible()
    await expect(card(page, 'By me').getByTestId('delete-quote')).toBeVisible()
    await expect(card(page, 'By Alex').getByTestId('edit-quote')).toHaveCount(0)
    await expect(card(page, 'By Alex').getByTestId('delete-quote')).toHaveCount(0)
    await expect(card(page, 'By Alex').getByTestId('favorite')).toBeVisible()
  })

  test('admins manage every quote', async ({ page }) => {
    await open(page, { role: 'Admin', seed: seedSet })
    await expect(page.getByTestId('edit-quote')).toHaveCount(4)
    await expect(page.getByTestId('delete-quote')).toHaveCount(4)
  })

  test('deleting asks for a confirmation', async ({ page }) => {
    const mock = await open(page, { role: 'Owner', seed: seedSet })
    await card(page, 'duck').getByTestId('delete-quote').click()
    await expect(page.getByRole('dialog')).toContainText('Delete this quote?')
    await expect(page.getByRole('dialog')).toContainText('Never trust a duck')
    await page.getByTestId('cancel-delete').click()
    await expect(cards(page)).toHaveCount(4)
    expect(mock.calls.some((call) => call.method === 'DELETE')).toBe(false)
    await card(page, 'duck').getByTestId('delete-quote').click()
    await page.getByTestId('confirm-delete').click()
    await expect(cards(page)).toHaveCount(3)
    await expect(card(page, 'duck')).toHaveCount(0)
    expect(mock.quotes.map((quote) => quote.id)).not.toContain('q1')
  })

  test('a failed delete keeps the dialog open', async ({ page }) => {
    const mock = await open(page, { role: 'Owner', seed: seedSet })
    mock.forceError = { match: /^DELETE quotes\/q1$/, status: 500 }
    await card(page, 'duck').getByTestId('delete-quote').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page.getByTestId('delete-failed')).toBeVisible()
    await expect(cards(page)).toHaveCount(4)
  })
})

test.describe('search and filters', () => {
  test('waits for the debounce and for two characters before searching', async ({ page }) => {
    const mock = await open(page, { seed: seedSet })
    const input = page.getByTestId('quote-search')
    await expect(page.getByTestId('search-hint')).toHaveText('Type at least 2 characters to search.')
    await input.pressSequentially('d', { delay: 30 })
    await page.waitForTimeout(600)
    expect(searches(mock)).toHaveLength(0)
    await expect(cards(page)).toHaveCount(4)
    await input.pressSequentially('uc', { delay: 30 })
    await expect(cards(page)).toHaveCount(1)
    await expect(cards(page)).toContainText('Never trust a duck')
    expect(searches(mock)).toHaveLength(1)
    expect(searches(mock)[0]!.query).toContain('search=duc')
  })

  test('searches text, context and names case-insensitively', async ({ page }) => {
    await open(page, { seed: seedSet })
    const input = page.getByTestId('quote-search')
    await input.fill('LAKE')
    await expect(cards(page)).toHaveCount(1)
    await input.fill('grandma')
    await expect(cards(page)).toContainText('morning person')
    await input.fill('sam')
    await expect(cards(page)).toContainText('Pizza is a vegetable')
  })

  test('shows no results with a way to clear, and treats % literally', async ({ page }) => {
    await open(page, { seed: seedSet })
    await page.getByTestId('quote-search').fill('%%')
    await expect(page.getByTestId('quotes-no-results')).toContainText('No matching quotes')
    await page.getByTestId('clear-filters').click()
    await expect(page.getByTestId('quote-search')).toHaveValue('')
    await expect(cards(page)).toHaveCount(4)
  })

  test('going back below two characters returns to the full list', async ({ page }) => {
    const mock = await open(page, { seed: seedSet })
    const input = page.getByTestId('quote-search')
    await input.fill('duck')
    await expect(cards(page)).toHaveCount(1)
    await input.fill('d')
    await expect(cards(page)).toHaveCount(4)
    expect(mock.calls.filter((call) => call.method === 'GET' && call.path === 'quotes').at(-1)!.query).not.toContain('search')
  })

  test('filters by the person who said it', async ({ page }) => {
    const mock = await open(page, { seed: seedSet })
    await page.getByTestId('filter-who').selectOption(alex.userId)
    await expect(cards(page)).toHaveCount(1)
    await expect(cards(page)).toContainText('duck')
    expect(mock.calls.filter((call) => call.query.includes(`attributedTo=${alex.userId}`))).not.toHaveLength(0)
    await page.getByTestId('filter-who').selectOption('')
    await expect(cards(page)).toHaveCount(4)
  })

  test('combines the filters', async ({ page }) => {
    await open(page, { seed: (m) => { seedSet(m); m.quotes[0]!.favorites.add(me); m.quotes[2]!.favorites.add(me) } })
    await page.getByTestId('filter-favorites').click()
    await expect(cards(page)).toHaveCount(2)
    await page.getByTestId('filter-who').selectOption(sam.userId)
    await expect(cards(page)).toHaveCount(1)
    await expect(cards(page)).toContainText('Pizza')
    await page.getByTestId('quote-search').fill('duck')
    await expect(page.getByTestId('quotes-no-results')).toBeVisible()
  })

  test('filter controls are mobile friendly', async ({ page }) => {
    await open(page, { seed: seedSet })
    await page.getByTestId('quote-search').fill('d')
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('favorites', () => {
  test('toggles a favorite optimistically with aria-pressed', async ({ page }) => {
    const mock = await open(page, { seed: (m) => seedQuote(m, { id: 'f1', text: 'Fav me', favoritedBy: [alex.userId] }) })
    const star = card(page, 'Fav me').getByTestId('favorite')
    await expect(star).toHaveAttribute('aria-pressed', 'false')
    await expect(star).toHaveAccessibleName('Favorite')
    await expect(star.getByTestId('favorite-count')).toHaveText('1')
    await star.click()
    await expect(star).toHaveAttribute('aria-pressed', 'true')
    await expect(star.getByTestId('favorite-count')).toHaveText('2')
    expect(mock.quotes[0]!.favorites.has(me)).toBe(true)
    expect(mock.calls.some((call) => call.method === 'PUT' && call.path === 'quotes/f1/favorite')).toBe(true)
    await star.click()
    await expect(star).toHaveAttribute('aria-pressed', 'false')
    await expect(star.getByTestId('favorite-count')).toHaveText('1')
    expect(mock.quotes[0]!.favorites.has(me)).toBe(false)
    expect(mock.calls.some((call) => call.method === 'DELETE' && call.path === 'quotes/f1/favorite')).toBe(true)
  })

  test('rolls back when the server refuses', async ({ page }) => {
    await open(page, { seed: (m) => { seedQuote(m, { id: 'f1', text: 'Fav me' }); m.failNextFavorite = 1 } })
    const star = card(page, 'Fav me').getByTestId('favorite')
    await star.click()
    await expect(page.getByTestId('quote-error')).toHaveText('Could not update your favorite. Please try again.')
    await expect(star).toHaveAttribute('aria-pressed', 'false')
    await expect(star.getByTestId('favorite-count')).toHaveText('0')
  })

  test('the favorites only filter asks the server and can be switched off', async ({ page }) => {
    const mock = await open(page, { seed: (m) => { seedSet(m); m.quotes[1]!.favorites.add(me) } })
    const toggle = page.getByTestId('filter-favorites')
    await expect(toggle).toHaveAttribute('aria-pressed', 'false')
    await toggle.click()
    await expect(toggle).toHaveAttribute('aria-pressed', 'true')
    await expect(cards(page)).toHaveCount(1)
    await expect(cards(page)).toContainText('morning person')
    expect(mock.calls.some((call) => call.query.includes('favorites=true'))).toBe(true)
    await toggle.click()
    await expect(cards(page)).toHaveCount(4)
  })

  test('shows the favorites empty state', async ({ page }) => {
    await open(page, { seed: seedSet })
    await page.getByTestId('filter-favorites').click()
    await expect(page.getByTestId('quotes-no-results')).toBeVisible()
  })
})

test.describe('random quote', () => {
  test('shows a random quote and shuffles to another one', async ({ page }) => {
    const mock = await open(page, { seed: (m) => { seedSet(m); m.randomQueue = ['q2', 'q3'] } })
    const random = page.getByTestId('random-card')
    await expect(random).toContainText('I am not a morning person')
    await expect(random.getByTestId('quote-speaker')).toHaveText('Grandma')
    await page.getByTestId('shuffle').click()
    await expect(random).toContainText('Pizza is a vegetable')
    expect(mock.calls.filter((call) => call.path === 'quotes/random')).toHaveLength(2)
    await expect(page.getByTestId('shuffle')).toHaveAccessibleName('Show another random quote')
  })

  test('handles a space without quotes (204) and picks up the first quote after adding', async ({ page }) => {
    const mock = await open(page)
    await expect(page.getByTestId('random-empty')).toHaveText('Add a quote to see a random one here.')
    await page.getByTestId('shuffle').click()
    await expect(page.getByTestId('random-empty')).toBeVisible()
    await page.getByTestId('add-quote').click()
    await page.locator('#quote-text').fill('First!')
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('random-card')).toContainText('First!')
    expect(mock.quotes).toHaveLength(1)
  })

  test('shows a message when the random quote cannot be loaded', async ({ page }) => {
    await open(page, { seed: (m) => { seedSet(m); m.failNextRandom = 2 } })
    await expect(page.getByTestId('random-failed')).toBeVisible()
    await page.getByTestId('shuffle').click()
    await expect(page.getByTestId('random-card')).toContainText('Never trust a duck')
  })

  test('shuffles to another quote when the shown one is deleted', async ({ page }) => {
    await open(page, { role: 'Owner', seed: (m) => { seedSet(m); m.randomQueue = ['q1', 'q2'] } })
    await expect(page.getByTestId('random-card')).toContainText('Never trust a duck')
    await card(page, 'duck').getByTestId('delete-quote').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page.getByTestId('random-card')).not.toContainText('Never trust a duck')
  })
})

test.describe('languages', () => {
  test('speaks Dutch and localizes dates and former members', async ({ page }) => {
    await open(page, { locale: 'nl', seed: seedSet })
    await expect(page.getByTestId('add-quote')).toHaveText('Quote toevoegen')
    await expect(page.getByTestId('random-card')).toContainText('Willekeurige quote')
    await expect(page.getByTestId('search-hint')).toHaveText('Typ minstens 2 tekens om te zoeken.')
    await expect(card(page, 'duck').getByTestId('quote-date')).toHaveText('1 jul 2026')
    await expect(card(page, 'old days').getByTestId('quote-speaker')).toHaveText('Voormalig lid')
    await expect(card(page, 'duck').getByTestId('favorite')).toHaveAccessibleName('Favoriet')
    await page.getByTestId('filter-favorites').click()
    await expect(page.getByTestId('quotes-no-results')).toContainText('Geen passende quotes')
    await page.getByTestId('add-quote').click()
    await page.getByTestId('submit-quote').click()
    await expect(page.getByTestId('error-text')).toHaveText('Vul de quote in.')
  })
})
