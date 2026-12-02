import type { Page, Route } from '@playwright/test'
import type { NotificationPreferences } from '../../app/utils/notificationPrefs'
import { defaultPreferences } from '../../app/utils/notificationPrefs'
import type { PushDevice } from '../../app/utils/push'

export interface PrefsCall {
  method: string
  path: string
  body: unknown
}

export interface NotificationPrefsMock {
  prefs: NotificationPreferences
  devices: PushDevice[]
  spaces: { id: string, name: string }[]
  calls: PrefsCall[]
  failLoad: number
  failSave: number
  saveStatus: number
  failSpaces: number
  failDevices: number
  rateLimitTest: boolean
  publicKey: string
}

export function newNotificationPrefsMock(overrides: Partial<NotificationPreferences> = {}): NotificationPrefsMock {
  return {
    prefs: { ...defaultPreferences('Europe/Brussels'), ...overrides },
    devices: [],
    spaces: [],
    calls: [],
    failLoad: 0,
    failSave: 0,
    saveStatus: 500,
    failSpaces: 0,
    failDevices: 0,
    rateLimitTest: false,
    publicKey: 'BEl62iUYgUivxIkv69yViEuiBIa-ib37J8xQmdSgs8YBEl62iUYgUivxIkv69yViEuiBIa-ib37J8xQmdSgs8YA',
  }
}

export function makeDevice(id: string, label: string, lastSuccessAt: string | null = null): PushDevice {
  return { id, label, createdAt: '2026-07-01T10:00:00Z', lastSuccessAt }
}

function problem(route: Route, status: number) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ status }) })
}

export async function mockNotificationPrefsApi(page: Page, mock: NotificationPrefsMock) {
  await page.route('**/api/spaces', async (route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    if (mock.failSpaces > 0) {
      mock.failSpaces -= 1
      return problem(route, 500)
    }
    return route.fulfill({ json: mock.spaces.map((space) => ({ ...space, type: 'Friends', memberCount: 3, myRole: 'Member', memberPreview: [] })) })
  })

  await page.route('**/api/me/notification-preferences', async (route) => {
    const request = route.request()
    const body = request.postData() ? request.postDataJSON() as Record<string, unknown> : undefined
    mock.calls.push({ method: request.method(), path: '/api/me/notification-preferences', body })
    if (request.method() === 'GET') {
      if (mock.failLoad > 0) {
        mock.failLoad -= 1
        return problem(route, 500)
      }
      return route.fulfill({ json: mock.prefs })
    }
    if (mock.failSave > 0) {
      mock.failSave -= 1
      return problem(route, mock.saveStatus)
    }
    mock.prefs = { ...mock.prefs, categories: body!.categories as never, mutedSpaceIds: body!.mutedSpaceIds as string[], quietHours: body!.quietHours as never }
    return route.fulfill({ json: mock.prefs })
  })

  await page.route('**/api/push/public-key', async (route) => {
    mock.calls.push({ method: 'GET', path: '/api/push/public-key', body: undefined })
    return route.fulfill({ json: { publicKey: mock.publicKey } })
  })

  await page.route(/\/api\/me\/push-subscriptions(\/|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/me\/push-subscriptions\/?/, '').split('/').filter(Boolean)
    const body = request.postData() ? request.postDataJSON() as Record<string, unknown> : undefined
    mock.calls.push({ method, path: url.pathname, body })

    if (parts.length === 0 && method === 'GET') {
      if (mock.failDevices > 0) {
        mock.failDevices -= 1
        return problem(route, 500)
      }
      return route.fulfill({ json: mock.devices })
    }
    if (parts.length === 0 && method === 'POST') {
      const device = makeDevice(`d-${mock.devices.length + 1}`, String(body?.label ?? ''))
      mock.devices.push(device)
      return route.fulfill({ status: 201, json: device })
    }
    const device = mock.devices.find((entry) => entry.id === parts[0])
    if (!device) return problem(route, 404)
    if (parts[1] === 'test') {
      if (mock.rateLimitTest) return problem(route, 429)
      return route.fulfill({ status: 204 })
    }
    mock.devices = mock.devices.filter((entry) => entry !== device)
    return route.fulfill({ status: 204 })
  })

  return mock
}

export interface BrowserPushStub {
  supported?: boolean
  permission?: NotificationPermission
  permissionAfterPrompt?: NotificationPermission
  subscribed?: boolean
}

export interface BrowserPushState {
  prompts: number
  subscribes: number
  unsubscribes: number
  appServerKeyLength: number
}

export async function stubBrowserPush(page: Page, options: BrowserPushStub = {}) {
  await page.addInitScript((config) => {
    const state = { prompts: 0, subscribes: 0, unsubscribes: 0, appServerKeyLength: 0, subscribed: config.subscribed, permission: config.permission }
    ;(window as unknown as Record<string, unknown>).__pushState = state
    if (!config.supported) {
      delete (window as unknown as Record<string, unknown>).PushManager
      return
    }
    const subscription = {
      endpoint: 'https://push.example.test/send/abc123',
      toJSON: () => ({ endpoint: 'https://push.example.test/send/abc123', keys: { p256dh: 'p256dh-key', auth: 'auth-key' } }),
      unsubscribe: async () => {
        state.unsubscribes += 1
        state.subscribed = false
        return true
      },
    }
    const registration = {
      pushManager: {
        getSubscription: async () => (state.subscribed ? subscription : null),
        subscribe: async (subscribeOptions: { applicationServerKey: Uint8Array }) => {
          state.subscribes += 1
          state.appServerKeyLength = subscribeOptions.applicationServerKey.length
          state.subscribed = true
          return subscription
        },
      },
    }
    Object.defineProperty(navigator, 'serviceWorker', { value: { ready: Promise.resolve(registration), register: async () => registration }, configurable: true })
    class FakeNotification {
      static get permission() {
        return state.permission
      }

      static async requestPermission() {
        state.prompts += 1
        state.permission = config.permissionAfterPrompt
        return state.permission
      }
    }
    Object.defineProperty(window, 'Notification', { value: FakeNotification, configurable: true, writable: true })
  }, {
    supported: options.supported ?? true,
    permission: options.permission ?? 'default',
    permissionAfterPrompt: options.permissionAfterPrompt ?? 'granted',
    subscribed: options.subscribed ?? false,
  })
}

export async function readBrowserPush(page: Page): Promise<BrowserPushState> {
  return page.evaluate(() => (window as unknown as { __pushState: BrowserPushState }).__pushState)
}
