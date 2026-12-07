import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn } from './mockApi'
import { makeDevice, mockNotificationPrefsApi, newNotificationPrefsMock, readBrowserPush, stubBrowserPush } from './mockNotificationPrefs'
import type { BrowserPushStub, NotificationPrefsMock } from './mockNotificationPrefs'

test.use({ timezoneId: 'Europe/Brussels', locale: 'en-GB' })

const noOverflow = async (page: Page) => {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
}

async function tapTargetsOk(page: Page) {
  const small = await page.evaluate(() => {
    const selector = 'main button, main a, main select, main input:not([type=hidden]):not([role=switch])'
    return [...document.querySelectorAll<HTMLElement>(selector)]
      .filter((element) => element.offsetParent !== null)
      .map((element) => ({ text: (element.textContent ?? '').trim().slice(0, 30), box: element.getBoundingClientRect() }))
      .filter(({ box }) => box.width > 0 && box.height < 43.5)
      .map(({ text, box }) => `${text} ${Math.round(box.width)}x${Math.round(box.height)}`)
  })
  expect(small).toEqual([])
}

interface Options {
  push?: BrowserPushStub
  seed?: (mock: NotificationPrefsMock) => void
  pushAvailable?: boolean
  path?: string
}

async function open(page: Page, options: Options = {}): Promise<NotificationPrefsMock> {
  const mock = newNotificationPrefsMock({ pushAvailable: options.pushAvailable ?? false })
  options.seed?.(mock)
  await mockSignedIn(page)
  await mockNotificationPrefsApi(page, mock)
  await stubBrowserPush(page, options.push)
  await page.goto(options.path ?? '/profile/notifications', { waitUntil: 'networkidle' })
  return mock
}

const sw = (page: Page, category: string, channel: string) => page.getByTestId(`pref-${category}-${channel}`)
const saveButton = (page: Page) => page.getByTestId('pref-save')
const putCalls = (mock: NotificationPrefsMock) => mock.calls.filter((call) => call.method === 'PUT')

test.describe('preferences matrix', () => {
  test('shows every category with in-app and email, defaults on', async ({ page }) => {
    await open(page)
    await expect(page.getByRole('heading', { name: 'Notification settings', level: 1 })).toBeVisible()
    for (const category of ['events', 'social', 'money', 'polls', 'memories', 'dates', 'couple', 'trips', 'system']) {
      await expect(page.getByTestId(`pref-group-${category}`)).toBeVisible()
      await expect(sw(page, category, 'inApp')).toBeChecked()
      await expect(sw(page, category, 'email')).toBeChecked()
      await expect(sw(page, category, 'push')).toHaveCount(0)
    }
    await expect(saveButton(page)).toBeDisabled()
  })

  test('locks the system in-app switch with an explanation', async ({ page }) => {
    await open(page)
    await expect(sw(page, 'system', 'inApp')).toBeDisabled()
    await expect(sw(page, 'system', 'inApp')).toBeChecked()
    await expect(page.getByTestId('pref-group-system')).toContainText('always appear in the app')
    await expect(sw(page, 'system', 'email')).toBeEnabled()
  })

  test('saves only after a change and sends the full preference shape', async ({ page }) => {
    const mock = await open(page)
    await sw(page, 'money', 'email').click({ force: true })
    await expect(saveButton(page)).toBeEnabled()
    await saveButton(page).click()
    await expect(page.getByTestId('pref-notice')).toHaveText('Settings saved')
    expect(putCalls(mock)).toHaveLength(1)
    const body = putCalls(mock)[0]!.body as { categories: Record<string, Record<string, boolean>>, mutedSpaceIds: string[], quietHours: { enabled: boolean } }
    expect(body.categories.money).toEqual({ inApp: true, email: false, push: false })
    expect(body.categories.events).toEqual({ inApp: true, email: true, push: false })
    expect(body.categories.system!.inApp).toBe(true)
    expect(body.mutedSpaceIds).toEqual([])
    expect(body.quietHours.enabled).toBe(false)
    await expect(saveButton(page)).toBeDisabled()
    await page.reload({ waitUntil: 'networkidle' })
    await expect(sw(page, 'money', 'email')).not.toBeChecked()
  })

  test('keeps the draft and shows an error when saving fails', async ({ page }) => {
    const mock = await open(page, { seed: (state) => { state.failSave = 1 } })
    await sw(page, 'polls', 'inApp').click({ force: true })
    await saveButton(page).click()
    await expect(page.getByTestId('pref-error')).toContainText('Could not save')
    await expect(sw(page, 'polls', 'inApp')).not.toBeChecked()
    await saveButton(page).click()
    await expect(page.getByTestId('pref-notice')).toHaveText('Settings saved')
    expect(putCalls(mock)).toHaveLength(2)
  })

  test('shows validation feedback from the server', async ({ page }) => {
    await open(page, { seed: (state) => { state.failSave = 1; state.saveStatus = 400 } })
    await sw(page, 'polls', 'inApp').click({ force: true })
    await saveButton(page).click()
    await expect(page.getByTestId('pref-error')).toContainText('not valid')
  })

  test('shows an error state with retry when loading fails', async ({ page }) => {
    await open(page, { seed: (state) => { state.failLoad = 2 } })
    await expect(page.getByRole('alert')).toContainText('Could not load your notification settings')
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByTestId('pref-group-events')).toBeVisible()
  })
})

test.describe('muted spaces', () => {
  test('lists spaces and saves muted ones, then unmutes', async ({ page }) => {
    const mock = await open(page, { seed: (state) => {
      state.spaces = [{ id: 's1', name: 'Family' }, { id: 's2', name: 'Book club' }]
      state.prefs.mutedSpaceIds = ['s2']
    } })
    await expect(page.getByTestId('pref-mute-s1')).not.toBeChecked()
    await expect(page.getByTestId('pref-mute-s2')).toBeChecked()
    await page.getByTestId('pref-mute-s1').click({ force: true })
    await page.getByTestId('pref-mute-s2').click({ force: true })
    await saveButton(page).click()
    await expect(page.getByTestId('pref-notice')).toHaveText('Settings saved')
    expect((putCalls(mock)[0]!.body as { mutedSpaceIds: string[] }).mutedSpaceIds).toEqual(['s1'])
  })

  test('shows an empty state when there are no spaces', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('pref-muted-none')).toBeVisible()
  })

  test('shows a retryable error when spaces cannot load', async ({ page }) => {
    await open(page, { seed: (state) => { state.failSpaces = 2; state.spaces = [{ id: 's1', name: 'Family' }] } })
    await expect(page.getByTestId('pref-muted-failed')).toBeVisible()
    await page.getByTestId('pref-muted-retry').click()
    await expect(page.getByTestId('pref-mute-s1')).toBeVisible()
  })
})

test.describe('quiet hours', () => {
  test('defaults the time zone to the browser and saves the window', async ({ page }) => {
    const mock = await open(page, { seed: (state) => { state.prefs.quietHours.timeZone = '' } })
    await expect(page.getByTestId('pref-quiet-start')).toHaveCount(0)
    await page.getByTestId('pref-quiet-enabled').click({ force: true })
    await expect(page.getByTestId('pref-quiet-zone')).toHaveValue('Europe/Brussels')
    await page.getByTestId('pref-quiet-start').fill('23:30')
    await page.getByTestId('pref-quiet-end').fill('06:45')
    await saveButton(page).click()
    await expect(page.getByTestId('pref-notice')).toHaveText('Settings saved')
    expect((putCalls(mock)[0]!.body as { quietHours: unknown }).quietHours).toEqual({ enabled: true, start: '23:30', end: '06:45', timeZone: 'Europe/Brussels' })
  })

  test('refuses equal start and end without calling the API', async ({ page }) => {
    const mock = await open(page)
    await page.getByTestId('pref-quiet-enabled').click({ force: true })
    await page.getByTestId('pref-quiet-start').fill('22:00')
    await page.getByTestId('pref-quiet-end').fill('22:00')
    await saveButton(page).click()
    await expect(page.getByTestId('pref-quiet')).toContainText('Start and end cannot be the same')
    expect(putCalls(mock)).toHaveLength(0)
  })
})

test.describe('push card', () => {
  test('is hidden and the push switches are absent when the server has no push', async ({ page }) => {
    await open(page, { pushAvailable: false })
    await expect(page.getByTestId('push-card')).toHaveCount(0)
    await expect(sw(page, 'events', 'push')).toHaveCount(0)
  })

  test('shows the push switch per category when available', async ({ page }) => {
    await open(page, { pushAvailable: true })
    await expect(sw(page, 'events', 'push')).not.toBeChecked()
    await expect(sw(page, 'system', 'push')).toBeEnabled()
  })

  test('explains that iOS needs Add to Home Screen when unsupported', async ({ page }) => {
    await open(page, { pushAvailable: true, push: { supported: false } })
    await expect(page.getByTestId('push-unsupported')).toContainText('Home Screen')
    await expect(page.getByTestId('push-enable')).toHaveCount(0)
  })

  test('explains how to re-enable when permission is denied', async ({ page }) => {
    await open(page, { pushAvailable: true, push: { permission: 'denied' } })
    await expect(page.getByTestId('push-denied')).toContainText('browser settings')
    await expect(page.getByTestId('push-enable')).toHaveCount(0)
  })

  test('never prompts until the button is clicked, then subscribes and registers', async ({ page }) => {
    const mock = await open(page, { pushAvailable: true })
    await expect(page.getByTestId('push-enable')).toBeVisible()
    expect((await readBrowserPush(page)).prompts).toBe(0)
    await page.getByTestId('push-enable').click()
    await expect(page.getByTestId('push-enabled')).toBeVisible()
    const browser = await readBrowserPush(page)
    expect(browser.prompts).toBe(1)
    expect(browser.subscribes).toBe(1)
    expect(browser.appServerKeyLength).toBe(65)
    const registration = mock.calls.find((call) => call.method === 'POST' && call.path === '/api/me/push-subscriptions')
    expect(registration?.body).toMatchObject({ endpoint: 'https://push.example.test/send/abc123', keys: { p256dh: 'p256dh-key', auth: 'auth-key' } })
    await expect(page.getByTestId('push-device')).toHaveCount(1)
    await expect(page.getByTestId('push-device')).toContainText('This device')
    await expect(page.getByTestId('push-device')).toContainText('Not used yet')
    await expect(page.locator('main')).not.toContainText('p256dh-key')
  })

  test('stays off when the permission prompt is dismissed or denied', async ({ page }) => {
    const mock = await open(page, { pushAvailable: true, push: { permissionAfterPrompt: 'denied' } })
    await page.getByTestId('push-enable').click()
    await expect(page.getByTestId('push-denied')).toBeVisible()
    expect(mock.calls.some((call) => call.method === 'POST' && call.path === '/api/me/push-subscriptions')).toBe(false)
  })

  test('lists devices, sends a test, and removes one', async ({ page }) => {
    const mock = await open(page, {
      pushAvailable: true,
      push: { permission: 'granted', subscribed: true },
      seed: (state) => { state.devices = [makeDevice('d1', 'Chrome on Android', '2026-07-15T08:30:00Z'), makeDevice('d2', 'Safari on iOS')] },
    })
    await expect(page.getByTestId('push-enabled')).toBeVisible()
    await expect(page.getByTestId('push-device')).toHaveCount(2)
    await expect(page.getByTestId('push-device').first()).toContainText('Last used')
    await page.getByRole('button', { name: 'Send a test notification to Chrome on Android' }).click()
    await expect(page.getByTestId('push-notice')).toHaveText('Test notification sent.')
    expect(mock.calls.some((call) => call.method === 'POST' && call.path === '/api/me/push-subscriptions/d1/test')).toBe(true)
    await page.getByRole('button', { name: 'Remove Safari on iOS' }).click()
    await expect(page.getByTestId('push-device')).toHaveCount(1)
    await expect(page.getByTestId('push-notice')).toHaveText('Device removed.')
  })

  test('shows a friendly message when tests are rate limited', async ({ page }) => {
    await open(page, {
      pushAvailable: true,
      push: { permission: 'granted', subscribed: true },
      seed: (state) => { state.devices = [makeDevice('d1', 'Chrome')]; state.rateLimitTest = true },
    })
    await page.getByTestId('push-test').click()
    await expect(page.getByTestId('push-error')).toContainText('Too many tests')
  })

  test('unsubscribes this browser when its device is removed', async ({ page }) => {
    await open(page, { pushAvailable: true })
    await page.getByTestId('push-enable').click()
    await expect(page.getByTestId('push-device')).toHaveCount(1)
    await page.getByTestId('push-remove').click()
    await expect(page.getByTestId('push-none')).toBeVisible()
    await expect(page.getByTestId('push-enable')).toBeVisible()
    expect((await readBrowserPush(page)).unsubscribes).toBe(1)
  })

  test('shows a retryable error when devices cannot load', async ({ page }) => {
    await open(page, { pushAvailable: true, seed: (state) => { state.failDevices = 2; state.devices = [makeDevice('d1', 'Chrome')] } })
    await expect(page.getByTestId('push-devices-failed')).toBeVisible()
    await page.getByTestId('push-devices-retry').click()
    await expect(page.getByTestId('push-device')).toHaveCount(1)
  })
})

test.describe('navigation and layout', () => {
  test('is reachable from the notifications page and the profile page', async ({ page }) => {
    await open(page, { path: '/notifications' })
    await page.getByTestId('notification-settings-link').click()
    await expect(page).toHaveURL(/\/profile\/notifications$/)
    await page.getByTestId('settings-back').click()
    await expect(page).toHaveURL(/\/profile$/)
    await page.getByTestId('profile-notification-settings').click()
    await expect(page).toHaveURL(/\/profile\/notifications$/)
  })

  test('fits a phone with comfortable tap targets', async ({ page }) => {
    await page.setViewportSize({ width: 375, height: 812 })
    await open(page, {
      pushAvailable: true,
      push: { permission: 'granted', subscribed: true },
      seed: (state) => {
        state.spaces = [{ id: 's1', name: 'Family with a rather long name for the weekend crew' }]
        state.devices = [makeDevice('d1', 'Chrome on Android with a long label')]
        state.prefs.quietHours.enabled = true
      },
    })
    await expect(page.getByTestId('push-device')).toBeVisible()
    await noOverflow(page)
    await tapTargetsOk(page)
    const box = await sw(page, 'events', 'email').evaluate((element) => element.closest('label')!.getBoundingClientRect().height)
    expect(box).toBeGreaterThanOrEqual(44)
    const fontSize = await page.getByTestId('pref-quiet-start').evaluate((element) => parseFloat(getComputedStyle(element).fontSize))
    expect(fontSize).toBeGreaterThanOrEqual(16)
  })
})
