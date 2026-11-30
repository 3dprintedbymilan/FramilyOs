import type { Page } from '@playwright/test'

export const profile = {
  id: '11111111-1111-1111-1111-111111111111',
  email: 'jamie@example.test',
  emailConfirmed: true,
  displayName: 'Jamie',
  birthday: null,
  locale: 'en',
  theme: 'system',
  hasAvatar: false,
  emailNotifications: true,
  createdAt: '2026-01-01T00:00:00Z',
}

export async function mockSignedIn(page: Page) {
  await page.route('**/api/accounts/me', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: profile }) : route.fallback())
  await page.route('**/api/accounts/invites', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: [] }) : route.fallback())
  await page.route('**/api/feed/updates**', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: { items: [], nextCursor: null } }) : route.fallback())
  await page.route('**/api/events/upcoming**', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: [] }) : route.fallback())
  await page.route('**/api/notifications/unread-count', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: { count: 0 } }) : route.fallback())
  await page.route('**/api/notifications?**', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: { items: [], nextCursor: null } }) : route.fallback())
  await page.route('**/api/notifications', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: { items: [], nextCursor: null } }) : route.fallback())
  await page.route('**/api/spaces', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: [] }) : route.fallback())
}

export async function mockSignedOut(page: Page) {
  await page.route('**/api/accounts/me', (route) =>
    route.fulfill({ status: 401, contentType: 'application/problem+json', body: '{}' }))
}
