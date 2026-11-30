import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeNotification, mockNotifications, seedMany, unreadOf } from './mockNotifications'
import type { MockNotification } from './mockNotifications'

const eventPayload = {
  eventId: 'event-1',
  title: 'Birthday BBQ',
  startsAt: '2026-12-24T18:00:00Z',
  timeZone: 'Europe/Brussels',
  spaceName: 'Family',
}

function allTypes(): MockNotification[] {
  return [
    makeNotification({ id: 'a-invited', type: 'event.invited', payload: eventPayload }),
    makeNotification({ id: 'a-updated', type: 'event.updated', payload: eventPayload }),
    makeNotification({ id: 'a-cancelled', type: 'event.cancelled', payload: eventPayload }),
    makeNotification({ id: 'a-reminder', type: 'event.reminder', payload: { ...eventPayload, hoursBefore: 24 } }),
    makeNotification({ id: 'a-removal', type: 'memory.removal_requested', payload: { mediaId: 'm-1', spaceName: 'Family', requestedBy: 'Sam' } }),
    makeNotification({ id: 'a-comment', type: 'feed.comment' }),
    makeNotification({ id: 'a-joined', type: 'space.member_joined', payload: { spaceName: 'Family', memberName: 'Robin' } }),
    makeNotification({ id: 'a-future', type: 'quiz.started', payload: { anything: 1 } }),
  ]
}

async function stubSpaces(page: Page) {
  await page.route('**/api/spaces/**', (route) =>
    route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, code: 'not_found' }) }))
}

async function open(page: Page, seed: MockNotification[], url = '/notifications') {
  await mockSignedIn(page)
  const mock = await mockNotifications(page, seed)
  await stubSpaces(page)
  await page.goto(url, { waitUntil: 'networkidle' })
  return mock
}

const bell = (page: Page) => page.getByTestId('notification-bell')
const badge = (page: Page) => page.getByTestId('notification-badge')
const items = (page: Page) => page.getByTestId('notification-item')

test.describe('bell badge', () => {
  test('shows the unread count with an accessible label', async ({ page }) => {
    await open(page, [makeNotification(), makeNotification(), makeNotification({ readAt: new Date().toISOString() }), makeNotification()], '/')
    await expect(badge(page)).toHaveText('3')
    await expect(bell(page)).toHaveAttribute('aria-label', 'Notifications, 3 unread')
  })

  test('is hidden when nothing is unread', async ({ page }) => {
    await open(page, [makeNotification({ readAt: new Date().toISOString() })], '/')
    await expect(bell(page)).toBeVisible()
    await expect(badge(page)).toHaveCount(0)
    await expect(bell(page)).toHaveAttribute('aria-label', 'Notifications')
  })

  test('caps the display at 99+', async ({ page }) => {
    await open(page, seedMany(120), '/')
    await expect(badge(page)).toHaveText('99+')
    await expect(bell(page)).toHaveAttribute('aria-label', 'Notifications, 99+ unread')
  })

  test('opens the notification page', async ({ page }) => {
    await open(page, [makeNotification()], '/')
    await bell(page).click()
    await expect(page).toHaveURL(/\/notifications$/)
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Notifications')
  })

  test('polls every minute', async ({ page }) => {
    await page.clock.install()
    const mock = await open(page, [makeNotification()], '/')
    await expect(badge(page)).toHaveText('1')
    mock.items.push(makeNotification(), makeNotification())
    await page.clock.fastForward(60_000)
    await expect(badge(page)).toHaveText('3')
  })

  test('refreshes when the window gets focus', async ({ page }) => {
    const mock = await open(page, [makeNotification()], '/')
    await expect(badge(page)).toHaveText('1')
    mock.items.push(makeNotification())
    await page.evaluate(() => window.dispatchEvent(new Event('focus')))
    await expect(badge(page)).toHaveText('2')
  })

  test('does not poll while the tab is hidden', async ({ page }) => {
    await page.clock.install()
    const mock = await open(page, [makeNotification()], '/')
    await page.evaluate(() => {
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' })
      document.dispatchEvent(new Event('visibilitychange'))
    })
    const before = mock.countRequests
    mock.items.push(makeNotification())
    await page.clock.fastForward(180_000)
    await page.waitForTimeout(300)
    expect(mock.countRequests).toBe(before)
    await expect(badge(page)).toHaveText('1')
    await page.evaluate(() => {
      Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' })
      document.dispatchEvent(new Event('visibilitychange'))
    })
    await expect(badge(page)).toHaveText('2')
  })

  test('stops polling after signing out', async ({ page }) => {
    await page.clock.install()
    await mockSignedIn(page)
    const mock = await mockNotifications(page, [makeNotification()])
    let signedIn = true
    await page.route('**/api/accounts/me', (route) =>
      route.request().method() === 'GET'
        ? (signedIn ? route.fulfill({ json: profile }) : route.fulfill({ status: 401, contentType: 'application/problem+json', body: '{}' }))
        : route.fallback())
    await page.route('**/api/accounts/logout', (route) => {
      signedIn = false
      return route.fulfill({ status: 204 })
    })
    await page.goto('/profile', { waitUntil: 'networkidle' })
    await expect(badge(page)).toHaveText('1')
    await page.getByRole('main').getByRole('button', { name: 'Sign out' }).click()
    await expect(page).toHaveURL(/\/login/)
    const before = mock.countRequests
    await page.clock.fastForward(180_000)
    await page.waitForTimeout(300)
    expect(mock.countRequests).toBe(before)
  })
})

test.describe('notification list', () => {
  test('renders every type in English with the event time in the payload zone', async ({ page }) => {
    await open(page, allTypes())
    await expect(items(page)).toHaveCount(8)
    await expect(items(page).filter({ hasText: 'You are invited to “Birthday BBQ”' })).toContainText(/Dec 24, 2026, 7:00\sPM/)
    await expect(items(page).filter({ hasText: 'was updated' })).toContainText('“Birthday BBQ” was updated.')
    await expect(items(page).filter({ hasText: 'was cancelled' })).toContainText('“Birthday BBQ” on')
    await expect(items(page).filter({ hasText: 'starts in 24 hours' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Sam asked to remove a memory.' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Alex commented on your post: “Nice photo”' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Robin joined the space.' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'You have a new notification.' })).toBeVisible()
    await expect(items(page).first()).toContainText('Family')
  })

  test('formats event times in the zone of the payload', async ({ page }) => {
    await open(page, [makeNotification({ type: 'event.invited', payload: { ...eventPayload, timeZone: 'America/New_York' } })])
    await expect(items(page).first()).toContainText(/Dec 24, 2026, 1:00\sPM/)
  })

  test('renders every type in Dutch', async ({ page }) => {
    await mockSignedIn(page)
    await page.route('**/api/accounts/me', (route) =>
      route.request().method() === 'GET' ? route.fulfill({ json: { ...profile, locale: 'nl' } }) : route.fallback())
    await mockNotifications(page, allTypes())
    await page.goto('/notifications', { waitUntil: 'networkidle' })
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Meldingen')
    await expect(items(page).filter({ hasText: 'Je bent uitgenodigd voor “Birthday BBQ”' })).toContainText('19:00')
    await expect(items(page).filter({ hasText: 'is aangepast' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'is geannuleerd' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'begint over 24 uur' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Sam vraagt om een herinnering te verwijderen.' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Alex reageerde op je bericht: “Nice photo”' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Robin is lid geworden van de ruimte.' })).toBeVisible()
    await expect(items(page).filter({ hasText: 'Je hebt een nieuwe melding.' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Alles als gelezen markeren' })).toBeVisible()
  })

  test('announces unread items to screen readers and styles them', async ({ page }) => {
    await open(page, [makeNotification({ id: 'u1' }), makeNotification({ id: 'r1', readAt: new Date().toISOString() })])
    const unread = page.locator('[data-testid="notification-item"][data-unread="true"]')
    await expect(unread).toHaveCount(1)
    await expect(unread).toContainText('Unread:')
    await expect(page.locator('[data-testid="notification-item"][data-unread="false"]')).not.toContainText('Unread:')
  })

  test('shows the empty state', async ({ page }) => {
    await open(page, [])
    await expect(page.getByRole('heading', { name: 'No notifications' })).toBeVisible()
    await expect(page.getByText('You are all caught up.')).toBeVisible()
    await expect(page.getByTestId('mark-all-read')).toHaveCount(0)
  })

  test('shows an error state that can be retried', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockNotifications(page, [makeNotification()])
    mock.failList = true
    await page.goto('/notifications', { waitUntil: 'networkidle' })
    await expect(page.getByRole('alert')).toContainText('Something went wrong')
    mock.failList = false
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(items(page)).toHaveCount(1)
  })

  test('loads more pages', async ({ page }) => {
    const mock = await open(page, seedMany(30))
    await expect(items(page)).toHaveCount(20)
    await page.getByTestId('load-more').click()
    await expect(items(page)).toHaveCount(30)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
    expect(mock.calls.some((call) => call.query.includes('cursor='))).toBe(true)
  })

  const targets: [string, string, RegExp][] = [
    ['event.invited', 'Birthday BBQ', /\/spaces\/space-1\/events\/event-1$/],
    ['event.updated', 'Birthday BBQ', /\/spaces\/space-1\/events\/event-1$/],
    ['event.reminder', 'Birthday BBQ', /\/spaces\/space-1\/events\/event-1$/],
    ['event.cancelled', 'Birthday BBQ', /\/spaces\/space-1\/events$/],
    ['memory.removal_requested', 'Sam', /\/spaces\/space-1\/memories$/],
    ['feed.comment', 'Alex', /\/spaces\/space-1\/feed$/],
    ['space.member_joined', 'Robin', /\/spaces\/space-1\/members$/],
  ]
  for (const [type, , url] of targets) {
    test(`clicking ${type} marks it read and navigates`, async ({ page }) => {
      const seed = allTypes()
      const target = seed.find((item) => item.type === type)!
      const mock = await open(page, seed)
      const before = unreadOf(mock)
      await expect(badge(page)).toHaveText(String(before))
      await page.locator(`[data-testid="notification-item"][data-type="${type}"]`).locator('.notification__main').first().click()
      await expect(page).toHaveURL(url)
      expect(mock.calls.some((call) => call.method === 'POST' && call.path === `${target.id}/read`)).toBe(true)
      expect(mock.items.find((item) => item.id === target.id)!.readAt).not.toBeNull()
      await expect(badge(page)).toHaveText(String(before - 1))
    })
  }

  test('unknown types are marked read without navigating', async ({ page }) => {
    const mock = await open(page, [makeNotification({ id: 'future', type: 'quiz.started', payload: {} })])
    await items(page).first().locator('.notification__main').click()
    await expect(items(page).first()).toHaveAttribute('data-unread', 'false')
    await expect(page).toHaveURL(/\/notifications$/)
    expect(mock.items[0]!.readAt).not.toBeNull()
    await expect(badge(page)).toHaveCount(0)
  })

  test('rolls back when marking as read fails', async ({ page }) => {
    const mock = await open(page, [makeNotification({ id: 'x', type: 'quiz.started', payload: {} }), makeNotification({ id: 'y', type: 'quiz.started', payload: {} })])
    await expect(badge(page)).toHaveText('2')
    mock.failNextRead = true
    await items(page).first().locator('.notification__main').click()
    await expect(page.getByRole('alert')).toContainText('did not work')
    await expect(page.locator('[data-testid="notification-item"][data-unread="true"]')).toHaveCount(2)
    await expect(badge(page)).toHaveText('2')
  })

  test('marks everything as read', async ({ page }) => {
    const mock = await open(page, seedMany(5))
    await expect(badge(page)).toHaveText('5')
    await page.getByTestId('mark-all-read').click()
    await expect(page.locator('[data-testid="notification-item"][data-unread="true"]')).toHaveCount(0)
    await expect(badge(page)).toHaveCount(0)
    expect(unreadOf(mock)).toBe(0)
    await expect(page.getByTestId('mark-all-read')).toBeDisabled()
  })

  test('rolls back mark all as read when it fails', async ({ page }) => {
    const mock = await open(page, seedMany(3))
    mock.failNextReadAll = true
    await page.getByTestId('mark-all-read').click()
    await expect(page.getByRole('alert')).toContainText('did not work')
    await expect(page.locator('[data-testid="notification-item"][data-unread="true"]')).toHaveCount(3)
    await expect(badge(page)).toHaveText('3')
  })

  test('dismisses one notification', async ({ page }) => {
    const mock = await open(page, seedMany(3))
    await expect(badge(page)).toHaveText('3')
    await items(page).first().getByRole('button', { name: 'Dismiss notification' }).click()
    await expect(items(page)).toHaveCount(2)
    await expect(badge(page)).toHaveText('2')
    expect(mock.items).toHaveLength(2)
    expect(mock.calls.some((call) => call.method === 'DELETE')).toBe(true)
  })

  test('puts a notification back when dismissing fails', async ({ page }) => {
    const mock = await open(page, seedMany(3))
    mock.failNextDismiss = true
    await items(page).nth(1).getByRole('button', { name: 'Dismiss notification' }).click()
    await expect(page.getByRole('alert')).toContainText('did not work')
    await expect(items(page)).toHaveCount(3)
    await expect(items(page).nth(1)).toContainText('Comment number 1')
    await expect(badge(page)).toHaveText('3')
  })

  test('home tab shows ten and links to all', async ({ page }) => {
    const mock = await open(page, seedMany(12), '/')
    await page.getByRole('tab', { name: 'Notifications' }).click()
    await expect(items(page)).toHaveCount(10)
    expect(mock.calls.some((call) => call.path === '' && call.query.includes('limit=10'))).toBe(true)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
    await page.getByTestId('see-all-notifications').click()
    await expect(page).toHaveURL(/\/notifications$/)
    await expect(items(page)).toHaveCount(12)
  })

  test('home tab keeps the empty state', async ({ page }) => {
    await open(page, [], '/')
    await page.getByRole('tab', { name: 'Notifications' }).click()
    await expect(page.getByRole('heading', { name: 'No notifications' })).toBeVisible()
  })

  test('items have 44px targets and the page does not scroll sideways at 375px', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, [
      makeNotification({ payload: { postId: 'p', commentId: 'c', spaceName: 'Family', commenterName: 'Alexandria-Maximiliaan', excerpt: 'A'.repeat(140) } }),
      ...allTypes(),
    ])
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
    for (const locator of [page.locator('.notification__main'), page.locator('.notification__dismiss'), page.getByTestId('mark-all-read')]) {
      for (const handle of await locator.all()) {
        const box = await handle.boundingBox()
        expect(box!.height).toBeGreaterThanOrEqual(44)
        expect(box!.width).toBeGreaterThanOrEqual(44)
      }
    }
  })
})

test.describe('header layout', () => {
  test('phones place the bell between the brand mark and the avatar', async ({ page, isMobile }) => {
    test.skip(!isMobile, 'mobile only')
    await open(page, [makeNotification()], '/')
    const brand = await page.locator('header.topbar .brand').boundingBox()
    const bellBox = await bell(page).boundingBox()
    const avatar = await page.getByTestId('topbar-profile').boundingBox()
    expect(bellBox!.width).toBeGreaterThanOrEqual(44)
    expect(bellBox!.height).toBeGreaterThanOrEqual(44)
    expect(avatar!.width).toBeGreaterThanOrEqual(44)
    expect(brand!.x + brand!.width).toBeLessThanOrEqual(bellBox!.x + 1)
    expect(bellBox!.x + bellBox!.width).toBeLessThanOrEqual(avatar!.x + 1)
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
  })

  test('375px wide header keeps targets and does not overflow with a 99+ badge', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, seedMany(150), '/')
    await expect(badge(page)).toHaveText('99+')
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
    for (const locator of [bell(page), page.getByTestId('topbar-profile')]) {
      const box = await locator.boundingBox()
      expect(box!.width).toBeGreaterThanOrEqual(44)
      expect(box!.height).toBeGreaterThanOrEqual(44)
    }
    const badgeBox = await badge(page).boundingBox()
    expect(badgeBox!.x + badgeBox!.width).toBeLessThanOrEqual(375)
  })

  test('desktop shows the bell before the language select', async ({ page, isMobile }) => {
    test.skip(isMobile, 'desktop only')
    await open(page, [makeNotification()], '/')
    const bellBox = await bell(page).boundingBox()
    const select = await page.locator('#locale').boundingBox()
    expect(bellBox!.x + bellBox!.width).toBeLessThanOrEqual(select!.x)
    expect(bellBox!.height).toBeGreaterThanOrEqual(44)
  })
})

test.describe('email notifications setting', () => {
  test('sends only the changed field', async ({ page }) => {
    await mockSignedIn(page)
    let body: Record<string, unknown> | null = null
    await page.route('**/api/accounts/me', (route) => {
      if (route.request().method() === 'PUT') {
        body = route.request().postDataJSON()
        return route.fulfill({ json: { ...profile, emailNotifications: false } })
      }
      return route.fulfill({ json: profile })
    })
    await page.goto('/profile', { waitUntil: 'networkidle' })
    const toggle = page.getByRole('switch', { name: 'Email notifications' })
    await expect(toggle).toBeChecked()
    const box = await toggle.boundingBox()
    expect(box!.height).toBeGreaterThanOrEqual(44)
    await toggle.click()
    await expect(toggle).not.toBeChecked()
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible()
    expect(body).toEqual({ emailNotifications: false })
    await expect(toggle).not.toBeChecked()
  })

  test('shows the stored value', async ({ page }) => {
    await mockSignedIn(page)
    await page.route('**/api/accounts/me', (route) =>
      route.request().method() === 'GET' ? route.fulfill({ json: { ...profile, emailNotifications: false } }) : route.fallback())
    await page.goto('/profile', { waitUntil: 'networkidle' })
    await expect(page.getByRole('switch', { name: 'Email notifications' })).not.toBeChecked()
  })

  test('is localized', async ({ page }) => {
    await mockSignedIn(page)
    await page.route('**/api/accounts/me', (route) =>
      route.request().method() === 'GET' ? route.fulfill({ json: { ...profile, locale: 'nl' } }) : route.fallback())
    await page.goto('/profile', { waitUntil: 'networkidle' })
    await expect(page.getByRole('switch', { name: 'E-mailmeldingen' })).toBeChecked()
  })
})
