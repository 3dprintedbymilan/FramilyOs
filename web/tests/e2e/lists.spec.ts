import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, sam } from './mockFeed'
import { listsNow, mockListsApi, newListsMock, seedList } from './mockLists'
import type { ListsMock, SeedList } from './mockLists'
import { mockCalendarApi, newCalendarMock } from './mockCalendar'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

interface Options {
  role?: 'Owner' | 'Admin' | 'Member'
  path?: string
  seed?: (mock: ListsMock) => void
  modules?: string[]
  locale?: 'en' | 'nl'
}

async function open(page: Page, options: Options = {}): Promise<ListsMock> {
  const role = options.role ?? 'Member'
  const mock = newListsMock(role)
  options.seed?.(mock)
  await page.clock.setFixedTime(mock.now)
  await mockSignedIn(page)
  if (options.locale) {
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: options.locale } }))
  }
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'calendar', 'lists'])])
  await mockListsApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/lists', { waitUntil: 'networkidle' })
  return mock
}

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main summary, main label.choice, main input:not([type=checkbox]):not([type=radio]):not([type=hidden]), main textarea'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null || getComputedStyle(element).position === 'fixed')
      .map((element) => ({ text: (element.textContent ?? element.getAttribute('aria-label') ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && (box.height < 43.5 || box.width < 43.5))
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

const me = jamie.userId
const item = (page: Page, text: string) => page.getByTestId('list-item').filter({ hasText: text })
const itemTexts = (page: Page) => page.getByTestId('open-items').getByTestId('item-text').allTextContents()
const lastCall = (mock: ListsMock, method: string, pattern: RegExp) => mock.calls.filter((call) => call.method === method && pattern.test(call.path)).at(-1)

const trip: SeedList = {
  id: 'l1',
  title: 'Trip checklist',
  kind: 'Checklist',
  items: [{ id: 'a', text: 'Book hotel', createdBy: me }, { id: 'b', text: 'Buy tickets', createdBy: me }, { id: 'c', text: 'Pack bags', done: true, createdBy: me }],
}

test.describe('list overview', () => {
  test('groups lists by kind with progress text and links to the list', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedList(mock, trip)
        seedList(mock, { id: 'l2', title: 'Summer bucket list', kind: 'BucketList', items: ['Skydive', { text: 'Sauna', done: true }] })
        seedList(mock, { id: 'l3', title: 'Old', kind: 'Checklist', archivedAt: '2026-06-01T00:00:00Z' })
      },
    })
    await expect(page.getByRole('heading', { level: 2, name: 'Lists' })).toBeVisible()
    await expect(page.getByTestId('list-group')).toHaveCount(2)
    await expect(page.getByTestId('list-card')).toHaveCount(2)
    const card = page.locator('[data-list-id="l1"]')
    await expect(card).toContainText('Trip checklist')
    await expect(card.getByTestId('list-progress-text')).toHaveText('1 of 3 done')
    await expect(card.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '1')
    await card.getByTestId('list-link').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/lists\/l1$/)
  })

  test('filters by kind and toggles archived lists', async ({ page }) => {
    const mock = await open(page, {
      seed: (seed) => {
        seedList(seed, trip)
        seedList(seed, { id: 'l2', title: 'Summer bucket list', kind: 'BucketList', items: ['Skydive'] })
        seedList(seed, { id: 'l3', title: 'Old list', kind: 'Checklist', archivedAt: '2026-06-01T00:00:00Z' })
      },
    })
    await page.getByTestId('chip-BucketList').click()
    await expect(page.getByTestId('list-card')).toHaveCount(1)
    await expect(page.getByTestId('chip-BucketList')).toHaveAttribute('aria-pressed', 'true')
    await expect(page).toHaveURL(/kind=BucketList/)
    expect(lastCall(mock, 'GET', /^lists$/)?.query).toContain('kind=BucketList')
    await page.getByTestId('chip-Wishlist').click()
    await expect(page.getByTestId('lists-empty')).toContainText('No lists of this kind')
    await page.getByTestId('chip-all').click()
    await page.getByTestId('archived-toggle').check()
    await expect(page.getByTestId('list-card')).toHaveCount(1)
    await expect(page.getByTestId('list-card')).toContainText('Old list')
    await expect(page.getByTestId('list-card')).toContainText('Archived')
  })

  test('shows loading, empty and error states with retry', async ({ page }) => {
    await open(page, { seed: (mock) => { mock.failNextList = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load the lists.')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('lists-empty')).toContainText('No lists yet')
  })

  test('loads more lists', async ({ page }) => {
    await open(page, { seed: (mock) => { for (let n = 0; n < 22; n++) seedList(mock, { title: `List ${n}` }) } })
    await expect(page.getByTestId('list-card')).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(page.getByTestId('list-card')).toHaveCount(22)
  })

  test('explains when the module is switched off', async ({ page }) => {
    await open(page, { modules: ['feed'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('fits a 375px screen with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, { seed: (mock) => { seedList(mock, trip) } })
    await expect(page.getByTestId('list-card')).toHaveCount(1)
    await noOverflow(page)
    await tapTargetsOk(page)
  })
})

test.describe('new list', () => {
  test('validates, creates the list and opens it', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/new' })
    await expect(async () => {
      await page.getByTestId('submit-list').click()
      await expect(page.getByTestId('error-title')).toContainText('Enter a title.', { timeout: 1500 })
    }).toPass()
    await expect(page.locator('#list-title')).toBeFocused()
    await page.locator('#list-title').fill('Camping gear')
    await page.getByTestId('kind-Packing').check()
    await page.getByTestId('submit-list').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/lists\/list-\d+$/)
    await expect(page.getByTestId('list-title')).toHaveText('Camping gear')
    expect(lastCall(mock, 'POST', /^lists$/)?.body).toEqual({ title: 'Camping gear', description: null, kind: 'Packing' })
  })

  test('creates a wishlist for a chosen member', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/new', role: 'Admin' })
    await page.locator('#list-title').fill('Alex birthday')
    await page.getByTestId('kind-Wishlist').check()
    await page.getByTestId('wishlist-owner').selectOption({ label: 'Alex' })
    await page.getByTestId('submit-list').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/lists\/list-\d+$/)
    expect(lastCall(mock, 'POST', /^lists$/)?.body).toMatchObject({ kind: 'Wishlist', wishlistOwnerUserId: alex.userId })
  })

  test('shows the server error when the list limit is reached', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/new', seed: (mock) => { mock.forceError = { match: /^POST lists$/, status: 409, code: 'limit_reached' } } })
    await page.locator('#list-title').fill('One too many')
    await page.getByTestId('submit-list').click()
    await expect(page.getByTestId('form-error')).toContainText('maximum number')
  })
})

test.describe('list page', () => {
  test('adds an item with Enter and keeps the input focused', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip) } })
    const input = page.getByTestId('new-item-text')
    await input.fill('Rent a car')
    await input.press('Enter')
    await expect(item(page, 'Rent a car')).toBeVisible()
    await expect(input).toHaveValue('')
    await expect(input).toBeFocused()
    await expect(page.getByTestId('list-progress-text')).toHaveText('1 of 4 done')
    expect(lastCall(mock, 'POST', /items$/)?.body).toMatchObject({ text: 'Rent a car', note: null, url: null, assigneeUserId: null, dueDate: null })
    await input.press('Enter')
    await expect(page.getByTestId('error-text')).toContainText('Enter some text.')
  })

  test('adds an item with details and opens its link safely', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip) } })
    await page.getByTestId('new-item-text').fill('Reserve campsite')
    await page.getByTestId('more-details').click()
    await page.locator('#new-item-note').fill('Ask about dogs')
    await page.locator('#new-item-url').fill('http://insecure.test')
    await page.getByTestId('add-item').click()
    await expect(page.getByTestId('error-url')).toBeVisible()
    await page.locator('#new-item-url').fill('https://camp.example/book')
    await page.getByTestId('item-assignee').selectOption({ label: 'Sam' })
    await page.getByTestId('item-due').fill('2026-07-20')
    await page.getByTestId('add-item').click()
    const row = item(page, 'Reserve campsite')
    await expect(row).toContainText('Ask about dogs')
    await expect(row.getByTestId('item-assignee-text')).toHaveText('For Sam')
    await expect(row.getByTestId('item-due-text')).toContainText('20 July')
    const link = row.getByTestId('item-link')
    await expect(link).toHaveAttribute('href', 'https://camp.example/book')
    await expect(link).toHaveAttribute('target', '_blank')
    await expect(link).toHaveAttribute('rel', /noopener/)
    expect(lastCall(mock, 'POST', /items$/)?.body).toMatchObject({ assigneeUserId: sam.userId, dueDate: '2026-07-20', url: 'https://camp.example/book' })
  })

  test('checks and unchecks optimistically with aria-checked', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip); seed.toggleDelay = 400 } })
    const toggle = item(page, 'Book hotel').getByTestId('item-toggle')
    await expect(toggle).toHaveAttribute('role', 'checkbox')
    await expect(toggle).toHaveAttribute('aria-checked', 'false')
    await toggle.click()
    await expect(page.getByTestId('done-items').getByTestId('item-text').filter({ hasText: 'Book hotel' })).toBeVisible()
    await expect(page.getByTestId('list-progress-text')).toHaveText('2 of 3 done')
    await expect(page.getByTestId('live-status')).toHaveText('Book hotel marked as done.')
    await expect(item(page, 'Book hotel').getByTestId('item-toggle')).toHaveAttribute('aria-checked', 'true')
    await expect.poll(() => lastCall(mock, 'PUT', /done$/)?.body).toEqual({ done: true })
  })

  test('rolls the check back when the server fails', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip); seed.failNextToggle = 1; seed.toggleDelay = 200 } })
    await item(page, 'Book hotel').getByTestId('item-toggle').click()
    await expect(page.getByTestId('list-error')).toContainText('Your change was undone')
    await expect(item(page, 'Book hotel').getByTestId('item-toggle')).toHaveAttribute('aria-checked', 'false')
    await expect(page.getByTestId('list-progress-text')).toHaveText('1 of 3 done')
  })

  test('edits and deletes an item', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip) } })
    await page.getByRole('button', { name: 'Edit Book hotel' }).click()
    await page.getByTestId('edit-text').fill('Book a nicer hotel')
    await page.getByTestId('save-item').click()
    await expect(item(page, 'Book a nicer hotel')).toBeVisible()
    expect(lastCall(mock, 'PUT', /items\/a$/)?.body).toMatchObject({ text: 'Book a nicer hotel' })

    await page.getByRole('button', { name: 'Edit Buy tickets' }).click()
    await page.getByTestId('edit-text').fill('')
    await page.getByTestId('save-item').click()
    await expect(page.getByRole('alert').filter({ hasText: 'Enter some text.' })).toBeVisible()
    await page.keyboard.press('Escape')

    await page.getByRole('button', { name: 'Delete Buy tickets' }).click()
    await page.getByTestId('confirm-delete-item').click()
    await expect(item(page, 'Buy tickets')).toHaveCount(0)
    await expect(page.getByTestId('list-progress-text')).toHaveText('1 of 2 done')
  })

  test('reorders with the up and down buttons and restores the order on failure', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip) } })
    expect(await itemTexts(page)).toEqual(['Book hotel', 'Buy tickets'])
    await expect(item(page, 'Book hotel').getByTestId('move-up')).toBeDisabled()
    await page.getByRole('button', { name: 'Move Buy tickets up' }).click()
    await expect.poll(() => itemTexts(page)).toEqual(['Buy tickets', 'Book hotel'])
    expect(lastCall(mock, 'POST', /reorder$/)?.body).toEqual({ itemIds: ['b', 'a', 'c'] })
    await expect(page.getByTestId('live-status')).toHaveText('Buy tickets moved to position 1 of 3.')

    mock.failNextReorder = 1
    await page.getByRole('button', { name: 'Move Book hotel up' }).click()
    await expect(page.getByTestId('list-error')).toContainText('restored')
    await expect.poll(() => itemTexts(page)).toEqual(['Buy tickets', 'Book hotel'])
  })

  test('shows loading failure and not found states', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/nope' })
    await expect(page.getByTestId('list-not-found')).toContainText('List not found')
  })

  test('shows the empty state for a list without items', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, { id: 'l1', title: 'Empty', kind: 'Shopping' }) } })
    await expect(page.getByTestId('items-empty')).toContainText('Nothing to buy')
  })

  test('renames, archives and deletes a list as its creator', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, { ...trip, createdBy: me }) } })
    await page.getByTestId('edit-list').click()
    await page.locator('#edit-list-title').fill('Trip to Rome')
    await page.getByTestId('save-list').click()
    await expect(page.getByTestId('list-title')).toHaveText('Trip to Rome')
    await page.getByTestId('archive-list').click()
    await expect(page.getByTestId('archived-badge')).toBeVisible()
    await expect(page.getByTestId('add-item-form')).toHaveCount(0)
    await page.getByTestId('archive-list').click()
    await expect(page.getByTestId('add-item-form')).toBeVisible()
    await page.getByTestId('delete-list').click()
    await page.getByTestId('confirm-delete-list').click()
    await expect(page).toHaveURL(/\/spaces\/s1\/lists$/)
    expect(mock.lists).toHaveLength(0)
  })

  test('hides management for lists you cannot manage', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, trip) } })
    await expect(page.getByTestId('edit-list')).toHaveCount(0)
    await expect(page.getByTestId('delete-list')).toHaveCount(0)
  })
})

test.describe('kinds', () => {
  test('bucket list shows completed items with their completion date', async ({ page }) => {
    await open(page, {
      path: '/spaces/s1/lists/l2',
      seed: (seed) => {
        seedList(seed, { id: 'l2', title: 'Bucket', kind: 'BucketList', items: ['Skydive', { id: 'x', text: 'Sauna', done: true, doneAt: '2026-06-12T12:00:00Z' }] })
      },
    })
    await expect(page.getByRole('heading', { name: /Still to do/ })).toBeVisible()
    const done = page.getByTestId('done-items')
    await expect(done.getByTestId('item-done-date')).toHaveText('Done on 12 Jun 2026')
    await expect(page.getByRole('heading', { name: /Done together/ })).toBeVisible()
  })

  test('shopping list clears completed items after a confirmation', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/lists/l3',
      seed: (seed) => {
        seedList(seed, { id: 'l3', title: 'Groceries', kind: 'Shopping', items: [{ text: 'Milk', createdBy: me }, { text: 'Eggs', done: true, createdBy: me }, { text: 'Bread', done: true, createdBy: me }] })
      },
    })
    await page.getByTestId('clear-completed').click()
    await expect(page.getByTestId('confirm-clear')).toHaveText('Remove 2 completed items')
    await page.getByTestId('confirm-clear').click()
    await expect(page.getByTestId('completed-section')).toHaveCount(0)
    await expect(item(page, 'Milk')).toBeVisible()
    expect(mock.calls.filter((call) => call.method === 'DELETE')).toHaveLength(2)
  })
})

test.describe('wishlist', () => {
  const gifts = (extra: SeedList = {}): SeedList => ({
    id: 'w1',
    title: 'Alex birthday',
    kind: 'Wishlist',
    createdBy: alex.userId,
    wishlistOwner: alex.userId,
    items: [
      { id: 'g1', text: 'Headphones', priceCents: 12950, url: 'https://shop.example/headphones' },
      { id: 'g2', text: 'Board game', reservedBy: sam.userId },
      { id: 'g3', text: 'Plant', reservedBy: me },
    ],
    ...extra,
  })

  test('lets another member reserve, see who reserved and release', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/w1', seed: (seed) => { seedList(seed, gifts()) } })
    await expect(page.getByTestId('visitor-note')).toBeVisible()
    const headphones = item(page, 'Headphones')
    await expect(headphones.getByTestId('item-price-text')).toContainText('129.50')
    await expect(headphones.getByTestId('item-link')).toHaveAttribute('target', '_blank')
    await expect(item(page, 'Board game').getByTestId('reserved-other')).toHaveText('Reserved by Sam')
    await expect(item(page, 'Plant').getByTestId('reserved-mine')).toHaveText('Reserved by you')
    await expect(item(page, 'Board game').getByTestId('reserve')).toHaveCount(0)
    await expect(headphones.getByTestId('item-toggle')).toHaveCount(0)

    await headphones.getByTestId('reserve').click()
    await expect(headphones.getByTestId('reserved-mine')).toBeVisible()
    expect(lastCall(mock, 'PUT', /g1\/reserve$/)).toBeTruthy()
    await headphones.getByTestId('release').click()
    await expect(headphones.getByTestId('reserve')).toBeVisible()
    expect(lastCall(mock, 'DELETE', /g1\/reserve$/)).toBeTruthy()
  })

  test('refreshes and explains when someone else reserved first', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/w1', seed: (seed) => { seedList(seed, gifts()) } })
    mock.lists[0]!.reservations.set('g1', sam.userId)
    await item(page, 'Headphones').getByTestId('reserve').click()
    await expect(page.getByTestId('list-error')).toContainText('already reserved')
    await expect(item(page, 'Headphones').getByTestId('reserved-other')).toHaveText('Reserved by Sam')
  })

  test('keeps reservations completely hidden from the owner and lets them mark gifts received', async ({ page }) => {
    const mock = await open(page, {
      path: '/spaces/s1/lists/w1',
      seed: (seed) => { seedList(seed, gifts({ createdBy: me, wishlistOwner: me })) },
    })
    await expect(page.getByTestId('owner-note')).toHaveText('Reservations are hidden from you so gifts stay a surprise.')
    await expect(page.getByTestId('visitor-note')).toHaveCount(0)
    await expect(page.getByTestId('reserve')).toHaveCount(0)
    await expect(page.getByTestId('release')).toHaveCount(0)
    await expect(page.getByTestId('reserved-other')).toHaveCount(0)
    await expect(page.getByTestId('reserved-mine')).toHaveCount(0)
    await expect(page.locator('main')).not.toContainText('Reserved')
    await expect(page.locator('main')).not.toContainText('Sam')

    const headphones = item(page, 'Headphones')
    await headphones.getByTestId('item-toggle').click()
    await expect(page.getByTestId('done-items').getByTestId('item-received')).toHaveText('Received')
    expect(lastCall(mock, 'PUT', /g1\/done$/)?.body).toEqual({ done: true })
    await expect(page.getByTestId('list-progress-text')).toHaveText('1 of 3 received')
  })
})

test.describe('presentation', () => {
  test('list page fits 375px with large tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, {
      path: '/spaces/s1/lists/l1',
      seed: (seed) => { seedList(seed, { ...trip, createdBy: me, description: 'Everything for the weekend away with a really long description to wrap' }) },
    })
    await expect(item(page, 'Book hotel')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    await page.getByTestId('more-details').click()
    await tapTargetsOk(page)
    await noOverflow(page)
  })

  test('renders in Dutch', async ({ page }) => {
    await open(page, { locale: 'nl', seed: (seed) => { seedList(seed, trip) } })
    await expect(page.getByRole('heading', { level: 2, name: 'Lijsten' })).toBeVisible()
    await expect(page.getByTestId('list-progress-text')).toHaveText('1 van 3 af')
    await expect(page.getByTestId('new-list')).toHaveText('Nieuwe lijst')
  })

  test('is reachable from the space home', async ({ page }) => {
    await open(page, { path: '/spaces/s1' })
    await page.getByTestId('module-tile').filter({ hasText: 'Lists' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/lists$/)
  })
})

test.describe('calendar', () => {
  test('shows list item due dates with their own icon and a text label', async ({ page }) => {
    const mock = newCalendarMock('Member')
    mock.items.push(
      { type: 'event', id: 'ev1', spaceId: 's1', title: 'Barbecue', start: '2026-07-18T16:00:00Z', end: null },
      { type: 'list_item', id: 'i1', spaceId: 's1', title: 'Book hotel', start: '2026-07-18', listId: 'l1' },
    )
    await page.clock.setFixedTime(listsNow)
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'events', 'calendar', 'lists'])])
    await mockCalendarApi(page, mock)
    await page.goto('/calendar', { waitUntil: 'networkidle' })
    await page.getByTestId('view-agenda').click()
    const row = page.locator('[data-testid="calendar-item"][data-type="list_item"]')
    await expect(row).toHaveCount(1)
    await expect(row).toContainText('List item')
    await expect(row).toContainText('Book hotel')
    await expect(row.locator('svg')).toHaveCount(1)
    await expect(row).toHaveAttribute('href', '/spaces/s1/lists/l1')
    const eventPath = await page.locator('[data-testid="calendar-item"][data-type="event"] svg path').first().getAttribute('d')
    const listPath = await row.locator('svg path').first().getAttribute('d')
    expect(listPath).not.toBe(eventPath)
  })
})

test.describe('backend additions', () => {
  const wish: SeedList = { id: 'w1', title: 'Gifts', kind: 'Wishlist', createdBy: alex.userId, wishlistOwner: alex.userId, items: [{ id: 'g1', text: 'Lamp', priceCents: 2500, createdBy: me }] }

  test('names the wishlist owner and prices in the list currency', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/w1', seed: (seed) => { seed.currency = 'USD'; seedList(seed, wish) } })
    await expect(page.getByTestId('wishlist-owner-name')).toHaveText("Alex's wishlist")
    await expect(item(page, 'Lamp').getByTestId('item-price-text')).toContainText('$25.00')
    await page.getByTestId('new-item-text').fill('Book')
    await page.getByTestId('more-details').click()
    await page.getByTestId('item-price').fill('9.5')
    await page.getByTestId('add-item').click()
    await expect(item(page, 'Book').getByTestId('item-price-text')).toContainText('$9.50')
  })

  test('still works without wishlistOwner and currency', async ({ page }) => {
    await open(page, { path: '/spaces/s1/lists/w1', seed: (seed) => { seed.legacy = true; seedList(seed, wish) } })
    await expect(page.getByTestId('list-title')).toHaveText('Gifts')
    await expect(page.getByTestId('wishlist-owner-name')).toHaveCount(0)
    await expect(item(page, 'Lamp').getByTestId('item-price-text')).toContainText('25.00')
  })

  test('explains list_archived and refetches', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/lists/l1', seed: (seed) => { seedList(seed, { ...trip, createdBy: me }) } })
    mock.lists[0]!.archivedAt = '2026-07-15T09:00:00Z'
    await page.getByTestId('new-item-text').fill('Too late')
    await page.getByTestId('add-item').click()
    await expect(page.getByTestId('list-error')).toContainText('was archived')
    await expect(page.getByTestId('archived-badge')).toBeVisible()
    await expect(page.getByTestId('add-item-form')).toHaveCount(0)
  })
})
