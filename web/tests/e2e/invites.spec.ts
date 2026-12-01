import { expect, test } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'

test('registering with a space invite lands in that space', async ({ page }) => {
  await mockSignedIn(page)
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
  let signedIn = false
  await page.route('**/api/accounts/me', (route) =>
    signedIn ? route.fulfill({ json: profile }) : route.fulfill({ status: 401, body: '{}' }))
  await page.route('**/api/accounts/register', (route) =>
    route.fulfill({ status: 201, json: { id: '33333333-3333-3333-3333-333333333333', spaceId: 's1' } }))
  await page.route('**/api/accounts/login', (route) => {
    signedIn = true
    return route.fulfill({ status: 204 })
  })

  await page.goto('/register?invite=single-use-code', { waitUntil: 'networkidle' })
  await page.getByLabel('Display name').fill('Jamie')
  await page.getByLabel('Email').fill('jamie@example.test')
  await page.getByLabel(/Password/).fill('correct horse battery')
  await page.getByRole('button', { name: 'Create account' }).click()

  await expect(page).toHaveURL(/\/spaces\/s1$/)
})

test('registering when email confirmation is required shows the inbox hint with a resend button', async ({ page }) => {
  await page.route('**/api/accounts/me', (route) => route.fulfill({ status: 401, body: '{}' }))
  await page.route('**/api/accounts/register', (route) =>
    route.fulfill({ status: 201, json: { id: '33333333-3333-3333-3333-333333333333', spaceId: null } }))
  await page.route('**/api/accounts/login', (route) =>
    route.fulfill({ status: 403, contentType: 'application/problem+json', body: JSON.stringify({ code: 'email_not_confirmed' }) }))
  let resent = false
  await page.route('**/api/accounts/email/resend', (route) => {
    resent = true
    return route.fulfill({ status: 202 })
  })

  await page.goto('/register?invite=code', { waitUntil: 'networkidle' })
  await page.getByLabel('Display name').fill('Jamie')
  await page.getByLabel('Email').fill('jamie@example.test')
  await page.getByLabel(/Password/).fill('correct horse battery')
  await page.getByRole('button', { name: 'Create account' }).click()

  await expect(page.getByRole('heading', { name: 'Check your inbox' })).toBeVisible()
  await page.getByTestId('resend-confirmation').click()
  await expect(page.getByText('Confirmation email sent.')).toBeVisible()
  expect(resent).toBe(true)
})

test('a member opening a used-up invite link is told they are already in the space', async ({ page }) => {
  await mockSignedIn(page)
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
  await page.route('**/api/spaces/invites/used-up-code', (route) =>
    route.fulfill({ json: { spaceName: 'Beach house', type: 'Friends', memberCount: 3, inviterDisplayName: 'Alex', alreadyMember: true } }))
  await page.route('**/api/spaces/invites/used-up-code/join', (route) =>
    route.fulfill({ json: { id: 's1', name: 'Beach house', type: 'Friends', memberCount: 3, myRole: 'Member', memberPreview: [] } }))

  await page.goto('/join/used-up-code', { waitUntil: 'networkidle' })
  await expect(page.getByTestId('already-member')).toBeVisible()
  await page.getByRole('button', { name: 'Open space' }).click()

  await expect(page).toHaveURL(/\/spaces\/s1$/)
})
