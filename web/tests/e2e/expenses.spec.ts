import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, sam } from './mockFeed'
import { formerId, mockExpensesApi, newExpensesMock, seedExpense, seedSettlement } from './mockExpenses'
import type { ExpensesMock, SeedExpense } from './mockExpenses'
import { makeNotification, mockNotifications } from './mockNotifications'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  path?: string
  seed?: (mock: ExpensesMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<ExpensesMock> {
  const role = options.role ?? 'Member'
  const mock = newExpensesMock(role)
  options.seed?.(mock)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'memories', 'expenses'])])
  await mockExpensesApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/expenses', { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main input:not([type=checkbox]):not([type=hidden]), dialog[open] button, dialog[open] select, dialog[open] input'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
      .map((element) => ({ text: (element.textContent ?? element.getAttribute('aria-label') ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

const ids = { me: jamie.userId, alex: alex.userId, sam: sam.userId }

const digits = (text: string | null) => Number((text ?? '').replace(/\D/g, ''))

async function previews(page: Page, userIds: string[]): Promise<Record<string, number>> {
  const result: Record<string, number> = {}
  for (const userId of userIds) result[userId] = digits(await page.getByTestId(`share-${userId}`).textContent())
  return result
}

function storedShares(mock: ExpensesMock): Record<string, number> {
  const last = mock.expenses.at(-1)!
  return Object.fromEntries(last.shares.map((share) => [share.userId, share.amountMinor]))
}

async function fillBasics(page: Page, description: string, amount: string) {
  await page.locator('#expense-description').fill(description)
  await page.locator('#expense-amount').fill(amount)
}

const lastPost = (mock: ExpensesMock) => mock.calls.filter((call) => call.method === 'POST' && call.path === 'expenses').at(-1)!.body as Record<string, any>

function pad(count: number): SeedExpense[] {
  return Array.from({ length: count }, (_, index) => ({
    id: `bulk-${String(index).padStart(2, '0')}`,
    description: `Bulk ${String(index).padStart(2, '0')}`,
    date: `2026-06-${String(28 - Math.floor(index / 2)).padStart(2, '0')}`,
    amountMinor: 1000 + index,
  }))
}

test.describe('expense list', () => {
  test('shows the empty state, the tabs and the add button', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('expenses-empty')).toBeVisible()
    await expect(page.getByTestId('new-expense')).toBeVisible()
    await expect(page.getByRole('tab')).toHaveText(['Expenses', 'Balances', 'Payments'])
    await expect(page.getByTestId('tab-expenses')).toHaveAttribute('aria-selected', 'true')
    await noOverflow(page)
  })

  test('lists expenses with payer, date, amount and my share', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedExpense(mock, { id: 'dinner', description: 'Dinner', amountMinor: 10000, date: '2026-07-10', paidBy: ids.alex })
        seedExpense(mock, { id: 'taxi', description: 'Taxi', amountMinor: 1500, date: '2026-07-12', paidBy: ids.me, split: { type: 'Equal', participants: [{ userId: ids.alex }, { userId: ids.sam }] } })
      },
    })
    const rows = page.getByTestId('expense-row')
    await expect(rows).toHaveCount(2)
    await expect(rows.first()).toContainText('Taxi')
    await expect(rows.first().getByTestId('expense-paid-by')).toHaveText('Paid by You on 12 Jul 2026')
    await expect(rows.first().getByTestId('expense-amount')).toHaveText('€15.00')
    await expect(rows.first().getByTestId('expense-my-share')).toHaveText('Not involved')
    await expect(rows.last().getByTestId('expense-paid-by')).toHaveText('Paid by Alex on 10 Jul 2026')
    await expect(rows.last().getByTestId('expense-my-share')).toHaveText('Your share: €33.34')
    await rows.last().click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/dinner$/)
  })

  test('pages with load more', async ({ page }) => {
    const mock = await open(page, { seed: (m) => pad(25).forEach((input) => seedExpense(m, input)) })
    await expect(page.getByTestId('expense-row')).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(page.getByTestId('expense-row')).toHaveCount(25)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
    expect(mock.calls.filter((call) => call.method === 'GET' && call.path === 'expenses').at(-1)!.query).toContain('cursor=20')
  })

  test('shows an error state that can be retried', async ({ page }) => {
    await open(page, { seed: (mock) => { mock.failNextList = 2; seedExpense(mock, { description: 'Dinner' }) } })
    await expect(page.getByRole('alert')).toContainText('Something went wrong')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('expense-row')).toHaveCount(1)
  })

  test('shows former members as Former member', async ({ page }) => {
    await open(page, { seed: (mock) => seedExpense(mock, { description: 'Old trip', paidBy: formerId }) })
    await expect(page.getByTestId('expense-paid-by')).toContainText('Paid by Former member')
  })

  test('respects a disabled module', async ({ page }) => {
    await open(page, { modules: ['feed', 'events', 'memories'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('has no horizontal scroll and 44px targets on every tab', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, {
      seed: (mock) => {
        seedExpense(mock, { id: 'a', description: 'A very long description that should wrap nicely instead of overflowing the screen width', amountMinor: 123456789 })
        seedSettlement(mock, { id: 'p', from: ids.sam, to: ids.alex, note: 'A long note that keeps going and going and going' })
      },
    })
    await noOverflow(page)
    await tapTargetsOk(page)
    await page.getByTestId('tab-balances').click()
    await expect(page.getByTestId('balance-currency-EUR')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    await page.getByTestId('tab-payments').click()
    await expect(page.getByTestId('settlement-row')).toHaveCount(1)
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('add an expense', () => {
  test('defaults: everyone selected, paid by me, EUR, today', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/new' })
    await expect(page.locator('#expense-paid-by')).toHaveValue(ids.me)
    await expect(page.locator('#expense-paid-by')).toContainText('Jamie (you)')
    await expect(page.locator('#expense-currency')).toHaveValue('EUR')
    await expect(page.locator('#expense-date')).toHaveValue('2026-07-15')
    for (const id of Object.values(ids)) await expect(page.getByTestId(`include-${id}`)).toBeChecked()
    await expect(page.getByTestId('split-equal')).toHaveAttribute('aria-pressed', 'true')
    await noOverflow(page)
  })

  test('equal split of 100.00 three ways previews and stores the same shares', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Dinner', '100.00')
    await expect(page.getByTestId(`share-${ids.me}`)).toHaveText('€33.34')
    await expect(page.getByTestId(`share-${ids.alex}`)).toHaveText('€33.33')
    await expect(page.getByTestId(`share-${ids.sam}`)).toHaveText('€33.33')
    const shown = await previews(page, Object.values(ids))
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock)).toEqual({
      description: 'Dinner',
      amountMinor: 10000,
      currency: 'EUR',
      date: '2026-07-15',
      paidByUserId: ids.me,
      split: { type: 'Equal', participants: [{ userId: ids.me }, { userId: ids.alex }, { userId: ids.sam }] },
    })
    expect(storedShares(mock)).toEqual(shown)
    await expect(page.getByTestId('detail-amount')).toHaveText('€100.00')
    await expect(page.getByTestId('share-row')).toHaveCount(3)
    await expect(page.getByTestId('share-row').first()).toContainText('€33.34')
  })

  test('0.01 split two ways gives the cent to the first by id', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Gum', '0.01')
    await page.getByTestId(`include-${ids.sam}`).uncheck()
    await expect(page.getByTestId(`share-${ids.me}`)).toHaveText('€0.01')
    await expect(page.getByTestId(`share-${ids.alex}`)).toHaveText('€0.00')
    await expect(page.getByTestId(`share-${ids.sam}`)).toHaveCount(0)
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock).amountMinor).toBe(1)
    expect(lastPost(mock).split.participants).toEqual([{ userId: ids.me }, { userId: ids.alex }])
    expect(storedShares(mock)).toEqual({ [ids.me]: 1, [ids.alex]: 0 })
  })

  test('JPY has no decimals', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await page.locator('#expense-currency').selectOption('JPY')
    await fillBasics(page, 'Ramen', '1000')
    await expect(page.getByTestId(`share-${ids.me}`)).toContainText('334')
    await expect(page.getByTestId(`share-${ids.alex}`)).toContainText('333')
    await page.locator('#expense-amount').fill('10.5')
    await page.locator('#expense-amount').blur()
    await expect(page.locator('#expense-amount-error')).toContainText('valid amount')
    await page.locator('#expense-amount').fill('1,000')
    const shown = await previews(page, Object.values(ids))
    expect(shown).toEqual({ [ids.me]: 334, [ids.alex]: 333, [ids.sam]: 333 })
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock).amountMinor).toBe(1000)
    expect(lastPost(mock).currency).toBe('JPY')
    expect(storedShares(mock)).toEqual(shown)
  })

  test('percentage split prefills an even split, shows remaining and sends basis points', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Groceries', '100.00')
    await page.getByTestId('split-percentage').click()
    await expect(page.getByTestId(`percent-${ids.me}`)).toHaveValue('33.34')
    await expect(page.getByTestId(`percent-${ids.alex}`)).toHaveValue('33.33')
    await expect(page.getByTestId('split-remaining')).toHaveText('100% is allocated')
    await page.getByTestId(`percent-${ids.me}`).fill('50')
    await page.getByTestId(`percent-${ids.alex}`).fill('30')
    await page.getByTestId(`percent-${ids.sam}`).fill('10')
    await expect(page.getByTestId('split-remaining')).toHaveText('10% left to allocate')
    await expect(page.getByTestId(`share-${ids.me}`)).toHaveText('–')
    await page.getByTestId('save-expense').click()
    await expect(page.getByTestId('split-error')).toHaveText('The percentages must add up to 100%.')
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)
    await page.getByTestId(`percent-${ids.sam}`).fill('25')
    await expect(page.getByTestId('split-remaining')).toHaveText('Over by 5%')
    await page.getByTestId(`percent-${ids.me}`).fill('45')
    await page.getByTestId(`percent-${ids.alex}`).fill('30.33')
    await page.getByTestId(`percent-${ids.sam}`).fill('24.67')
    await expect(page.getByTestId('split-remaining')).toHaveText('100% is allocated')
    const shown = await previews(page, Object.values(ids))
    expect(shown).toEqual({ [ids.me]: 4500, [ids.alex]: 3033, [ids.sam]: 2467 })
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock).split).toEqual({
      type: 'Percentage',
      participants: [
        { userId: ids.me, percentBasisPoints: 4500 },
        { userId: ids.alex, percentBasisPoints: 3033 },
        { userId: ids.sam, percentBasisPoints: 2467 },
      ],
    })
    expect(storedShares(mock)).toEqual(shown)
    await expect(page.getByTestId('detail-split')).toHaveText('Percentage')
    await expect(page.getByTestId('share-row').first()).toContainText('45%')
  })

  test('percentage rounding: leftover cents follow the largest remainders', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Tip', '0.07')
    await page.getByTestId('split-percentage').click()
    await page.getByTestId(`percent-${ids.me}`).fill('33.33')
    await page.getByTestId(`percent-${ids.alex}`).fill('33.33')
    await page.getByTestId(`percent-${ids.sam}`).fill('33.34')
    const shown = await previews(page, Object.values(ids))
    expect(Object.values(shown).reduce((a, b) => a + b, 0)).toBe(7)
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(storedShares(mock)).toEqual(shown)
  })

  test('exact split shows remaining and overflow and sends integer amounts', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Hotel', '10.00')
    await page.getByTestId('split-exact').click()
    await expect(page.getByTestId(`exact-${ids.me}`)).toHaveValue('3.34')
    await expect(page.getByTestId('split-remaining')).toHaveText('The full amount is allocated')
    await page.getByTestId(`exact-${ids.me}`).fill('5')
    await page.getByTestId(`exact-${ids.alex}`).fill('3')
    await page.getByTestId(`exact-${ids.sam}`).fill('1')
    await expect(page.getByTestId('split-remaining')).toHaveText('€1.00 left to allocate')
    await page.getByTestId(`exact-${ids.sam}`).fill('4')
    await expect(page.getByTestId('split-remaining')).toHaveText('Over by €2.00')
    await page.getByTestId('save-expense').click()
    await expect(page.getByTestId('split-error')).toHaveText('The amounts must add up to the total.')
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)
    await page.getByTestId(`exact-${ids.sam}`).fill('2')
    await expect(page.getByTestId('split-remaining')).toHaveText('The full amount is allocated')
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock).split.participants).toEqual([
      { userId: ids.me, amountMinor: 500 },
      { userId: ids.alex, amountMinor: 300 },
      { userId: ids.sam, amountMinor: 200 },
    ])
    expect(storedShares(mock)).toEqual({ [ids.me]: 500, [ids.alex]: 300, [ids.sam]: 200 })
  })

  test('exact split follows the amount until a person edits an input', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/new' })
    await page.getByTestId('split-exact').click()
    await expect(page.getByTestId('split-remaining')).toHaveText('Enter the total amount first')
    await page.locator('#expense-amount').fill('9')
    await expect(page.getByTestId(`exact-${ids.sam}`)).toHaveValue('3.00')
    await page.getByTestId(`exact-${ids.sam}`).fill('4')
    await page.locator('#expense-amount').fill('12')
    await expect(page.getByTestId(`exact-${ids.me}`)).toHaveValue('3.00')
    await expect(page.getByTestId('split-remaining')).toContainText('left to allocate')
  })

  test('paid by can be someone else', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Fuel', '40')
    await page.locator('#expense-paid-by').selectOption(ids.alex)
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock).paidByUserId).toBe(ids.alex)
    await expect(page.getByTestId('detail-paid-by')).toHaveText('Alex')
  })

  test('remembers the last used currency', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/new' })
    await page.locator('#expense-currency').selectOption('USD')
    await fillBasics(page, 'Coffee', '4.50')
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    await page.goto('/spaces/s1/expenses/new', { waitUntil: 'networkidle' })
    await expect(page.locator('#expense-currency')).toHaveValue('USD')
  })

  test('validates on the client before sending anything', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    await page.getByTestId('save-expense').click()
    await expect(page.locator('#expense-description-error')).toHaveText('Enter a description.')
    await expect(page.locator('#expense-amount-error')).toHaveText('Enter an amount.')
    await expect(page.locator('#expense-description')).toBeFocused()
    await page.getByTestId(`include-${ids.me}`).uncheck()
    await page.getByTestId(`include-${ids.alex}`).uncheck()
    await page.getByTestId(`include-${ids.sam}`).uncheck()
    await fillBasics(page, 'Dinner', '12.345')
    await page.getByTestId('save-expense').click()
    await expect(page.locator('#expense-amount-error')).toContainText('valid amount')
    await expect(page.getByTestId('split-error')).toHaveText('Select at least one participant.')
    expect(mock.calls.filter((call) => call.method === 'POST')).toHaveLength(0)
  })

  const serverErrors: [string, string][] = [
    ['unsupported_currency', 'This currency is not supported.'],
    ['percentages_must_sum_to_100', 'The percentages must add up to 100%.'],
    ['amounts_must_sum_to_total', 'The amounts must add up to the total.'],
    ['invalid_participant', 'Every participant must be a current member of this space.'],
  ]
  for (const [code, message] of serverErrors) {
    test(`shows the server error ${code}`, async ({ page }) => {
      const mock = await open(page, { path: '/spaces/s1/expenses/new' })
      mock.forceExpenseError = { status: 400, code, errors: { Whatever: ['English server text'] } }
      await fillBasics(page, 'Dinner', '10')
      await page.getByTestId('save-expense').click()
      await expect(page.getByRole('alert').filter({ hasText: message })).toBeVisible()
      await expect(page).toHaveURL(/\/expenses\/new$/)
    })
  }

  test('shows field errors returned by the server', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    mock.forceExpenseError = { status: 400, code: 'validation_failed', errors: { description: ['Server says no.'], date: ['Date is out of range.'] } }
    await fillBasics(page, 'Dinner', '10')
    await page.getByTestId('save-expense').click()
    await expect(page.locator('#expense-description-error')).toHaveText('Server says no.')
    await expect(page.locator('#expense-date-error')).toHaveText('Date is out of range.')
  })

  test('shows a friendly message on a concurrent edit conflict', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    mock.forceExpenseError = { status: 409, code: 'conflict' }
    await fillBasics(page, 'Dinner', '10')
    await page.getByTestId('save-expense').click()
    await expect(page.getByTestId('form-failure')).toContainText('Reload the page')
  })

  test('shows a generic failure and keeps the input', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/new' })
    mock.forceExpenseError = { status: 500 }
    await fillBasics(page, 'Dinner', '10')
    await page.getByTestId('save-expense').click()
    await expect(page.getByTestId('form-failure')).toHaveText('Could not save the expense. Please try again.')
    await expect(page.locator('#expense-description')).toHaveValue('Dinner')
  })

  test('shows the server refusal of a date too far ahead', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'Future', '10')
    await page.locator('#expense-date').fill('2026-07-20')
    await page.getByTestId('save-expense').click()
    await expect(page.locator('#expense-date-error')).toHaveText('Date is out of range.')
  })

  test('asks before leaving with unsaved changes', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/new' })
    await page.locator('#expense-description').fill('Draft')
    page.once('dialog', (dialog) => void dialog.dismiss())
    await page.getByRole('link', { name: 'Cancel' }).click()
    await expect(page).toHaveURL(/\/expenses\/new$/)
    page.once('dialog', (dialog) => void dialog.accept())
    await page.getByRole('link', { name: 'Cancel' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses$/)
  })

  test('leaving a pristine form needs no confirmation', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/new' })
    await page.getByRole('link', { name: 'Cancel' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses$/)
  })

  test('works at 375px with 44px targets in every split mode', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: '/spaces/s1/expenses/new' })
    await fillBasics(page, 'A rather long description for a small screen to wrap around', '1234567.89')
    for (const type of ['equal', 'percentage', 'exact']) {
      await page.getByTestId(`split-${type}`).click()
      await noOverflow(page)
      await tapTargetsOk(page)
    }
    const checkHeights = await page.locator('.person__check').evaluateAll((labels) => labels.map((label) => label.getBoundingClientRect().height))
    for (const height of checkHeights) expect(height).toBeGreaterThanOrEqual(44)
    const fontSize = await page.locator('#expense-amount').evaluate((element) => getComputedStyle(element).fontSize)
    expect(Number.parseFloat(fontSize)).toBeGreaterThanOrEqual(16)
  })
})

test.describe('expense details, edit and delete', () => {
  const seedOne = (mock: ExpensesMock) => seedExpense(mock, {
    id: 'mine',
    description: 'Cinema',
    amountMinor: 3000,
    paidBy: ids.me,
    createdBy: ids.me,
    split: { type: 'Percentage', participants: [{ userId: ids.me, percentBasisPoints: 5000 }, { userId: ids.alex, percentBasisPoints: 2500 }, { userId: ids.sam, percentBasisPoints: 2500 }] },
  })

  test('shows the details with the shares table', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/mine', seed: seedOne })
    await expect(page.getByTestId('detail-description')).toHaveText('Cinema')
    await expect(page.getByTestId('detail-amount')).toHaveText('€30.00')
    await expect(page.getByTestId('detail-paid-by')).toHaveText('You')
    await expect(page.getByTestId('detail-split')).toHaveText('Percentage')
    const rows = page.getByTestId('share-row')
    await expect(rows).toHaveCount(3)
    await expect(rows.nth(0)).toContainText('You')
    await expect(rows.nth(0)).toContainText('50%')
    await expect(rows.nth(0)).toContainText('€15.00')
    await expect(rows.nth(1)).toContainText('€7.50')
    await noOverflow(page)
  })

  test('shows a not found state', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/nope' })
    await expect(page.getByTestId('expense-not-found')).toBeVisible()
  })

  test('the creator can edit; the form is prefilled and a change is saved with PUT', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/mine', seed: seedOne })
    await page.getByTestId('edit-expense').click()
    await expect(page).toHaveURL(/\/expenses\/mine\/edit$/)
    await expect(page.locator('#expense-description')).toHaveValue('Cinema')
    await expect(page.locator('#expense-amount')).toHaveValue('30.00')
    await expect(page.getByTestId('split-percentage')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByTestId(`percent-${ids.me}`)).toHaveValue('50')
    await expect(page.getByTestId(`percent-${ids.alex}`)).toHaveValue('25')
    await page.locator('#expense-amount').fill('40,00')
    await expect(page.getByTestId(`share-${ids.me}`)).toHaveText('€20.00')
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/expenses\/mine$/)
    const put = mock.calls.find((call) => call.method === 'PUT')!
    expect(put.path).toBe('expenses/mine')
    expect((put.body as Record<string, unknown>).amountMinor).toBe(4000)
    await expect(page.getByTestId('detail-amount')).toHaveText('€40.00')
    await expect(page.getByText('Last edited')).toBeVisible()
  })

  test('editing an exact split keeps the stored amounts', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/expenses/ex/edit',
      seed: (m) => seedExpense(m, {
        id: 'ex',
        createdBy: ids.me,
        amountMinor: 1000,
        split: { type: 'Exact', participants: [{ userId: ids.me, amountMinor: 700 }, { userId: ids.alex, amountMinor: 300 }] },
      }),
    })
    await expect(page.getByTestId(`exact-${ids.me}`)).toHaveValue('7.00')
    await expect(page.getByTestId(`exact-${ids.alex}`)).toHaveValue('3.00')
    await expect(page.getByTestId(`include-${ids.sam}`)).not.toBeChecked()
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/expenses\/ex$/)
    expect((mock.calls.find((call) => call.method === 'PUT')!.body as any).split.participants).toEqual([
      { userId: ids.me, amountMinor: 700 },
      { userId: ids.alex, amountMinor: 300 },
    ])
  })

  test('members cannot edit or delete expenses of others', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/theirs', seed: (mock) => seedExpense(mock, { id: 'theirs', createdBy: ids.alex }) })
    await expect(page.getByTestId('expense-detail')).toBeVisible()
    await expect(page.getByTestId('edit-expense')).toHaveCount(0)
    await expect(page.getByTestId('delete-expense')).toHaveCount(0)
    await page.goto('/spaces/s1/expenses/theirs/edit', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('expense-forbidden')).toBeVisible()
    await expect(page.getByTestId('expense-form')).toHaveCount(0)
  })

  test('admins can edit and delete expenses of others', async ({ page }) => {
    await open(page, { role: 'Admin', path: '/spaces/s1/expenses/theirs', seed: (mock) => seedExpense(mock, { id: 'theirs', createdBy: ids.alex }) })
    await expect(page.getByTestId('edit-expense')).toBeVisible()
    await expect(page.getByTestId('delete-expense')).toBeVisible()
  })

  test('an expense with a former member cannot be edited', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses/old/edit', seed: (mock) => seedExpense(mock, { id: 'old', createdBy: ids.me, paidBy: formerId }) })
    await expect(page.getByTestId('expense-locked')).toBeVisible()
    await page.goto('/spaces/s1/expenses/old', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('detail-paid-by')).toHaveText('Former member')
    await expect(page.getByTestId('share-row').filter({ hasText: 'Former member' })).toHaveCount(0)
  })

  test('shows former members in the shares table', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses/old',
      seed: (mock) => seedExpense(mock, { id: 'old', paidBy: ids.alex, split: { type: 'Equal', participants: [{ userId: ids.me }, { userId: formerId }] } }),
    })
    await expect(page.getByTestId('share-row').filter({ hasText: 'Former member' })).toHaveCount(1)
  })

  test('deleting asks for confirmation and removes the expense', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/mine', seed: seedOne })
    await page.getByTestId('delete-expense').click()
    await expect(page.getByRole('dialog')).toContainText('Delete this expense?')
    await page.getByTestId('cancel-delete').click()
    await expect(page.getByRole('dialog')).toBeHidden()
    expect(mock.calls.filter((call) => call.method === 'DELETE')).toHaveLength(0)
    await page.getByTestId('delete-expense').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses$/)
    await expect(page.getByTestId('expenses-empty')).toBeVisible()
    expect(mock.expenses).toHaveLength(0)
  })

  test('shows an error when deleting fails', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses/mine', seed: seedOne })
    mock.failNextDelete = 1
    await page.getByTestId('delete-expense').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page.getByTestId('delete-failed')).toBeVisible()
    await page.getByTestId('confirm-delete').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses$/)
  })
})

test.describe('balances', () => {
  const seedDebt = (mock: ExpensesMock) => seedExpense(mock, { id: 'dinner', description: 'Dinner', amountMinor: 3000, paidBy: ids.alex })

  test('shows the empty state', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses?tab=balances' })
    await expect(page.getByTestId('balances-empty')).toBeVisible()
  })

  test('lists debtors first, highlights my net with text and suggests transfers', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses?tab=balances', seed: seedDebt })
    const section = page.getByTestId('balance-currency-EUR')
    await expect(section).toBeVisible()
    await expect(page.getByTestId('my-net-EUR')).toContainText('Overall you owe €10.00')
    const rows = section.getByTestId('balance-row')
    await expect(rows).toHaveCount(3)
    await expect(rows.nth(0)).toContainText('You owe €10.00')
    await expect(rows.nth(1)).toContainText('Sam owes €10.00')
    await expect(rows.nth(2)).toContainText('Alex is owed €20.00')
    const suggestions = section.getByTestId('suggestion')
    await expect(suggestions).toHaveCount(2)
    await expect(suggestions.nth(0)).toContainText('You should pay Alex €10.00')
    await expect(suggestions.nth(1)).toContainText('Sam should pay Alex €10.00')
    await expect(page.getByTestId('record-suggestion').first()).toHaveAccessibleName('Record payment: You should pay Alex €10.00')
  })

  test('my net is described in words when I am owed or settled', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses?tab=balances', seed: (mock) => seedExpense(mock, { paidBy: ids.me, amountMinor: 3000 }) })
    await expect(page.getByTestId('my-net-EUR')).toContainText('Overall you are owed €20.00')
    await expect(page.getByTestId('balance-row').last()).toContainText('You are owed €20.00')
    await expect(page.getByTestId('suggestion').first()).toContainText('Alex should pay You €10.00')
  })

  test('records a payment from a suggestion with a prefilled dialog', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses?tab=balances', seed: seedDebt })
    await page.getByTestId('record-suggestion').first().click()
    const dialog = page.getByRole('dialog')
    await expect(dialog).toContainText('Record a payment')
    await expect(page.locator('#settle-from')).toHaveValue(ids.me)
    await expect(page.locator('#settle-to')).toHaveValue(ids.alex)
    await expect(page.locator('#settle-amount')).toHaveValue('10.00')
    await expect(page.locator('#settle-currency')).toHaveValue('EUR')
    await expect(page.locator('#settle-date')).toHaveValue('2026-07-15')
    await page.locator('#settle-note').fill('Bank transfer')
    await page.getByTestId('save-settlement').click()
    await expect(dialog).toBeHidden()
    const post = mock.calls.find((call) => call.method === 'POST' && call.path === 'settlements')!
    expect(post.body).toEqual({ fromUserId: ids.me, toUserId: ids.alex, amountMinor: 1000, currency: 'EUR', date: '2026-07-15', note: 'Bank transfer' })
    await expect(page.getByTestId('my-net-EUR')).toContainText('You are all settled up')
    await expect(page.getByTestId('suggestion')).toHaveCount(1)
    await expect(page.getByTestId('suggestion')).toContainText('Sam should pay Alex')
    await page.getByTestId('tab-payments').click()
    await expect(page.getByTestId('settlement-row')).toHaveCount(1)
    await expect(page.getByTestId('settlement-text')).toHaveText('You paid Alex')
  })

  test('balances sum to zero and settle-up balances everything out', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses?tab=balances',
      seed: (mock) => {
        seedExpense(mock, { paidBy: ids.alex, amountMinor: 10000 })
        seedExpense(mock, { paidBy: ids.sam, amountMinor: 2500, split: { type: 'Exact', participants: [{ userId: ids.me, amountMinor: 2000 }, { userId: ids.alex, amountMinor: 500 }] } })
        seedSettlement(mock, { from: ids.me, to: ids.alex, amountMinor: 500 })
      },
    })
    // hand computed: me -3334 -2000 +500 = -4834, sam +2500 -3333 = -833, alex +10000 -3333 -500 -500 = +5667
    const rows = page.getByTestId('balance-row')
    await expect(rows).toHaveCount(3)
    await expect(rows.nth(0)).toContainText('You owe €48.34')
    await expect(rows.nth(1)).toContainText('Sam owes €8.33')
    await expect(rows.nth(2)).toContainText('Alex is owed €56.67')
    const suggestions = page.getByTestId('suggestion')
    await expect(suggestions).toHaveCount(2)
    await expect(suggestions.nth(0)).toContainText('You should pay Alex €48.34')
    await expect(suggestions.nth(1)).toContainText('Sam should pay Alex €8.33')
  })

  test('shows one section per currency, alphabetically', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses?tab=balances',
      seed: (mock) => {
        seedExpense(mock, { currency: 'USD', paidBy: ids.alex, amountMinor: 3000 })
        seedExpense(mock, { currency: 'JPY', paidBy: ids.alex, amountMinor: 3000 })
        seedExpense(mock, { currency: 'EUR', paidBy: ids.me, amountMinor: 3000 })
      },
    })
    await expect(page.locator('[data-testid^="balance-currency-"] h3')).toHaveText(['EUR', 'JPY', 'USD'])
    await expect(page.getByTestId('my-net-EUR')).toContainText('you are owed')
    await expect(page.getByTestId('my-net-JPY')).toContainText('you owe')
    await expect(page.getByTestId('my-net-JPY')).toContainText('1,000')
  })

  test('shows former members and offers no record button for them', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses?tab=balances',
      seed: (mock) => seedExpense(mock, { paidBy: formerId, amountMinor: 3000, split: { type: 'Equal', participants: [{ userId: ids.me }, { userId: ids.alex }, { userId: formerId }] } }),
    })
    await expect(page.getByTestId('balance-row').filter({ hasText: 'Former member' })).toHaveCount(1)
    await expect(page.getByTestId('suggestion').filter({ hasText: 'Former member' })).toHaveCount(2)
    await expect(page.getByTestId('record-suggestion')).toHaveCount(0)
  })

  test('shows an error state that can be retried', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses?tab=balances', seed: (m) => { m.failNextBalances = 2; seedDebt(m) } })
    await expect(page.getByRole('alert')).toContainText('Something went wrong')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('balance-currency-EUR')).toBeVisible()
    expect(mock.calls.filter((call) => call.path === 'balances')).toHaveLength(3)
  })

  test('works at 375px', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: '/spaces/s1/expenses?tab=balances', seed: seedDebt })
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('payments', () => {
  test('shows the empty state', async ({ page }) => {
    await open(page, { path: '/spaces/s1/expenses?tab=payments' })
    await expect(page.getByTestId('settlements-empty')).toBeVisible()
  })

  test('lists payments newest first with notes', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses?tab=payments',
      seed: (mock) => {
        seedSettlement(mock, { id: 'old', from: ids.sam, to: ids.alex, amountMinor: 1000, createdAt: '2026-07-10T10:00:00Z' })
        seedSettlement(mock, { id: 'new', from: ids.me, to: ids.alex, amountMinor: 2550, note: 'Cash', createdAt: '2026-07-14T10:00:00Z', createdBy: ids.me })
      },
    })
    const rows = page.getByTestId('settlement-row')
    await expect(rows).toHaveCount(2)
    await expect(rows.first()).toContainText('You paid Alex')
    await expect(rows.first()).toContainText('€25.50')
    await expect(rows.first()).toContainText('Cash')
    await expect(rows.last()).toContainText('Sam paid Alex')
  })

  test('pages with load more', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses?tab=payments',
      seed: (mock) => Array.from({ length: 25 }, (_, index) => seedSettlement(mock, { id: `p-${index}`, amountMinor: 100 + index, createdAt: new Date(Date.UTC(2026, 6, 1, 0, index)).toISOString() })),
    })
    await expect(page.getByTestId('settlement-row')).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(page.getByTestId('settlement-row')).toHaveCount(25)
  })

  test('only managers can delete, with confirmation', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/expenses?tab=payments',
      seed: (m) => {
        seedSettlement(m, { id: 'theirs', from: ids.sam, to: ids.alex, createdBy: ids.sam, createdAt: '2026-07-10T10:00:00Z' })
        seedSettlement(m, { id: 'mine', from: ids.me, to: ids.alex, createdBy: ids.me, createdAt: '2026-07-11T10:00:00Z' })
      },
    })
    await expect(page.getByTestId('settlement-row')).toHaveCount(2)
    await expect(page.getByTestId('delete-settlement')).toHaveCount(1)
    await page.getByTestId('delete-settlement').click()
    await expect(page.getByRole('dialog')).toContainText('Delete this payment?')
    await page.getByTestId('cancel-delete').click()
    expect(mock.settlements).toHaveLength(2)
    await page.getByTestId('delete-settlement').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page.getByTestId('settlement-row')).toHaveCount(1)
    expect(mock.settlements.map((item) => item.id)).toEqual(['theirs'])
    await expect(page.getByTestId('delete-settlement')).toHaveCount(0)
  })

  test('admins can delete payments of others', async ({ page }) => {
    await open(page, { role: 'Admin', path: '/spaces/s1/expenses?tab=payments', seed: (m) => seedSettlement(m, { createdBy: ids.sam }) })
    await expect(page.getByTestId('delete-settlement')).toHaveCount(1)
  })

  test('deleting a payment updates the balances', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/expenses?tab=payments',
      seed: (m) => {
        seedExpense(m, { paidBy: ids.alex, amountMinor: 3000 })
        seedSettlement(m, { id: 'mine', from: ids.me, to: ids.alex, amountMinor: 1000, createdBy: ids.me })
      },
    })
    await page.getByTestId('delete-settlement').click()
    await page.getByTestId('confirm-delete').click()
    await expect(page.getByTestId('settlements-empty')).toBeVisible()
    await page.getByTestId('tab-balances').click()
    await expect(page.getByTestId('my-net-EUR')).toContainText('Overall you owe €10.00')
  })

  test('records a payment with the dialog and validates it', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses?tab=payments' })
    await page.getByTestId('record-payment').click()
    await expect(page.locator('#settle-from')).toHaveValue(ids.me)
    await expect(page.locator('#settle-to')).not.toHaveValue(ids.me)
    await page.getByTestId('save-settlement').click()
    await expect(page.getByRole('dialog').getByRole('alert').first()).toHaveText('Enter an amount.')
    await page.locator('#settle-to').selectOption(ids.me)
    await page.locator('#settle-amount').fill('12,5')
    await page.getByTestId('save-settlement').click()
    await expect(page.getByRole('dialog')).toContainText('Choose two different people.')
    await page.locator('#settle-to').selectOption(ids.sam)
    await page.getByTestId('save-settlement').click()
    await expect(page.getByRole('dialog')).toBeHidden()
    expect(mock.settlements).toHaveLength(1)
    expect(mock.settlements[0]).toMatchObject({ from: ids.me, to: ids.sam, amountMinor: 1250, currency: 'EUR' })
    await expect(page.getByTestId('settlement-row')).toHaveCount(1)
  })

  test('shows the server refusal when a member records a payment between others', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/expenses?tab=payments' })
    await page.getByTestId('record-payment').click()
    await page.locator('#settle-from').selectOption(ids.alex)
    await page.locator('#settle-to').selectOption(ids.sam)
    await page.locator('#settle-amount').fill('5')
    await page.getByTestId('save-settlement').click()
    await expect(page.getByTestId('settlement-failure')).toHaveText('You can only record payments you are part of.')
    expect(mock.settlements).toHaveLength(0)
  })

  test('admins may record payments between others', async ({ page }) => {
    const mock = await open(page, { role: 'Admin', path: '/spaces/s1/expenses?tab=payments' })
    await page.getByTestId('record-payment').click()
    await page.locator('#settle-from').selectOption(ids.alex)
    await page.locator('#settle-to').selectOption(ids.sam)
    await page.locator('#settle-amount').fill('5')
    await page.getByTestId('save-settlement').click()
    await expect(page.getByTestId('settlement-row')).toHaveCount(1)
    expect(mock.settlements).toHaveLength(1)
  })

  test('the dialog fits at 375px with 44px targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { path: '/spaces/s1/expenses?tab=payments' })
    await page.getByTestId('record-payment').click()
    await expect(page.getByRole('dialog')).toBeVisible()
    await tapTargetsOk(page)
    await noOverflow(page)
  })
})

test.describe('tabs', () => {
  test('switch with the keyboard and keep the choice in the URL', async ({ page }) => {
    await open(page)
    await page.getByTestId('tab-expenses').focus()
    await page.keyboard.press('ArrowRight')
    await expect(page).toHaveURL(/tab=balances$/)
    await expect(page.getByTestId('tab-balances')).toBeFocused()
    await expect(page.getByTestId('tab-balances')).toHaveAttribute('aria-selected', 'true')
    await page.getByTestId('tab-payments').click()
    await expect(page).toHaveURL(/tab=payments$/)
    await page.getByTestId('tab-expenses').click()
    await expect(page).not.toHaveURL(/tab=/)
  })

  test('the module is reachable from the space overview', async ({ page }) => {
    await open(page, { path: '/spaces/s1', modules: ['expenses'] })
    await page.getByTestId('module-tile').filter({ hasText: 'Expenses' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses$/)
    await expect(page.getByTestId('new-expense')).toBeVisible()
  })
})

test.describe('Dutch', () => {
  test('uses Dutch labels, dates and comma decimals', async ({ page }) => {
    const mock = await open(page, {
      locale: 'nl',
      path: '/spaces/s1/expenses',
      seed: (m) => seedExpense(m, { id: 'dinner', description: 'Diner', amountMinor: 123456, paidBy: ids.alex, date: '2026-07-10' }),
    })
    await expect(page.getByRole('tab')).toHaveText(['Uitgaven', 'Saldo\'s', 'Betalingen'])
    await expect(page.getByTestId('new-expense')).toHaveText('Uitgave toevoegen')
    await expect(page.getByTestId('expense-amount')).toHaveText(/^€\s1\.234,56$/)
    await expect(page.getByTestId('expense-paid-by')).toContainText('Betaald door Alex op')
    await expect(page.getByTestId('expense-my-share')).toContainText('Jouw deel: €')
    await page.getByTestId('new-expense').click()
    await expect(page.getByRole('heading', { level: 2, name: 'Een uitgave toevoegen' })).toBeVisible()
    await fillBasics(page, 'Pizza', '100,00')
    await expect(page.getByTestId(`share-${ids.me}`)).toHaveText(/€\s33,34/)
    await page.getByTestId('split-percentage').click()
    await expect(page.getByTestId(`percent-${ids.me}`)).toHaveValue('33,34')
    await expect(page.getByTestId('split-remaining')).toHaveText('100% is verdeeld')
    await page.getByTestId('split-equal').click()
    await page.locator('#expense-amount').fill('12,345')
    await page.getByTestId('save-expense').click()
    await expect(page.locator('#expense-amount-error')).toContainText('geldig bedrag')
    await page.locator('#expense-amount').fill('1.234,50')
    await page.getByTestId('save-expense').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/expenses\/expense-/)
    expect(lastPost(mock).amountMinor).toBe(123450)
    await expect(page.getByTestId('detail-split')).toHaveText('Gelijk')
  })

  test('shows Dutch balances and payments', async ({ page }) => {
    await open(page, {
      locale: 'nl',
      path: '/spaces/s1/expenses?tab=balances',
      seed: (m) => {
        seedExpense(m, { paidBy: ids.alex, amountMinor: 3000 })
        seedSettlement(m, { from: ids.sam, to: ids.alex, amountMinor: 500 })
      },
    })
    await expect(page.getByTestId('my-net-EUR')).toContainText('In totaal ben jij')
    await expect(page.getByTestId('suggestion').first()).toContainText('moet')
    await expect(page.getByTestId('record-suggestion').first()).toHaveText('Betaling registreren')
    await page.getByTestId('tab-payments').click()
    await expect(page.getByTestId('settlement-text')).toHaveText('Sam betaalde Alex')
  })

  test('localises Former member', async ({ page }) => {
    await open(page, { locale: 'nl', seed: (m) => seedExpense(m, { paidBy: formerId }) })
    await expect(page.getByTestId('expense-paid-by')).toContainText('Betaald door Voormalig lid')
  })
})

test.describe('notifications', () => {
  async function openNotifications(page: Page, locale?: 'nl') {
    await mockSignedIn(page)
    if (locale) await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale } }))
    await page.route('**/api/spaces/**', (route) =>
      route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, code: 'not_found' }) }))
    await mockNotifications(page, [
      makeNotification({
        id: 'x-expense',
        type: 'expense.added',
        spaceId: 's1',
        spaceName: 'Beach house',
        payload: { expenseId: 'e1', description: 'Dinner', amountMinor: 123456, currency: 'EUR', spaceName: 'Beach house', addedBy: 'Alex' },
      }),
      makeNotification({
        id: 'x-settlement',
        type: 'settlement.recorded',
        spaceId: 's1',
        spaceName: 'Beach house',
        payload: { settlementId: 's1', amountMinor: 1500, currency: 'JPY', spaceName: 'Beach house', fromName: 'Sam', toName: 'Jamie' },
      }),
    ])
    await page.goto('/notifications', { waitUntil: 'networkidle' })
  }

  test('renders the new types in English and links to the expenses', async ({ page }) => {
    await openNotifications(page)
    const items = page.getByTestId('notification-item')
    await expect(items).toHaveCount(2)
    await expect(items.filter({ hasText: 'Alex added' })).toContainText('Alex added “Dinner” (€1,234.56) in Beach house.')
    await expect(items.filter({ hasText: 'Sam paid' })).toContainText(/Sam paid Jamie ¥1,500 in Beach house\./)
    for (const item of await items.all()) await expect(item.locator('a.notification__main')).toHaveAttribute('href', '/spaces/s1/expenses')
  })

  test('renders the new types in Dutch', async ({ page }) => {
    await openNotifications(page, 'nl')
    const items = page.getByTestId('notification-item')
    await expect(items.filter({ hasText: 'Alex voegde' })).toContainText('voegde “Dinner” (€ 1.234,56) toe in Beach house.')
    await expect(items.filter({ hasText: 'Sam betaalde' })).toContainText('Sam betaalde Jamie')
  })
})
