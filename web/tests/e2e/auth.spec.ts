import { expect, test } from '@playwright/test'
import { mockSignedIn, mockSignedOut, profile } from './mockApi'

test('anonymous visitors are sent to the sign-in page', async ({ page }) => {
  await mockSignedOut(page)
  await page.goto('/events', { waitUntil: 'networkidle' })
  await expect(page).toHaveURL(/\/login\?redirect=(%2F|\/)events/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Sign in')
})

test('signing in shows the home page and the user name', async ({ page }) => {
  let signedIn = false
  await page.route('**/api/accounts/me', (route) =>
    signedIn ? route.fulfill({ json: profile }) : route.fulfill({ status: 401, body: '{}' }))
  await page.route('**/api/accounts/login', (route) => {
    signedIn = true
    return route.fulfill({ status: 204 })
  })
  await page.goto('/login', { waitUntil: 'networkidle' })
  await page.getByLabel('Email').fill('jamie@example.test')
  await page.getByLabel('Password').fill('correct horse battery')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/$/)
  await expect(page.getByTestId('topbar-profile')).toHaveText('J')
})

test('wrong credentials show an error', async ({ page }) => {
  await mockSignedOut(page)
  await page.route('**/api/accounts/login', (route) =>
    route.fulfill({ status: 401, contentType: 'application/problem+json', body: JSON.stringify({ code: 'invalid_credentials' }) }))
  await page.goto('/login', { waitUntil: 'networkidle' })
  await page.getByLabel('Email').fill('jamie@example.test')
  await page.getByLabel('Password').fill('nope')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('alert')).toContainText('Email or password is incorrect.')
})

test('unconfirmed email offers to resend the confirmation', async ({ page }) => {
  await mockSignedOut(page)
  await page.route('**/api/accounts/login', (route) =>
    route.fulfill({ status: 403, contentType: 'application/problem+json', body: JSON.stringify({ code: 'email_not_confirmed' }) }))
  await page.route('**/api/accounts/email/resend', (route) => route.fulfill({ status: 202 }))
  await page.goto('/login', { waitUntil: 'networkidle' })
  await page.getByLabel('Email').fill('jamie@example.test')
  await page.getByLabel('Password').fill('correct horse battery')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('button', { name: 'Send confirmation again' }).click()
  await expect(page.getByText('Confirmation email sent.')).toBeVisible()
})

test('registration prefills the invitation code and shows server validation', async ({ page }) => {
  await mockSignedOut(page)
  await page.route('**/api/accounts/register', (route) =>
    route.fulfill({
      status: 400,
      contentType: 'application/problem+json',
      body: JSON.stringify({ errors: { password: ['Passwords must be at least 10 characters.'] } }),
    }))
  await page.goto('/register?invite=abc123', { waitUntil: 'networkidle' })
  await expect(page.getByLabel('Invitation code')).toHaveValue('abc123')
  await page.getByLabel('Display name').fill('Jamie')
  await page.getByLabel('Email').fill('jamie@example.test')
  await page.getByLabel(/Password/).fill('short')
  await page.getByRole('button', { name: 'Create account' }).click()
  await expect(page.getByText('Passwords must be at least 10 characters.')).toBeVisible()
})

test('forgot password never reveals whether the account exists', async ({ page }) => {
  await mockSignedOut(page)
  await page.route('**/api/accounts/password/forgot', (route) => route.fulfill({ status: 202 }))
  await page.goto('/forgot-password', { waitUntil: 'networkidle' })
  await page.getByLabel('Email').fill('nobody@example.test')
  await page.getByRole('button', { name: 'Send reset link' }).click()
  await expect(page.getByRole('status')).toContainText('If an account exists')
})

test('profile changes can be saved', async ({ page }) => {
  await mockSignedIn(page)
  let body: Record<string, unknown> = {}
  await page.route('**/api/accounts/me', (route) => {
    if (route.request().method() === 'PUT') {
      body = route.request().postDataJSON()
      return route.fulfill({ json: { ...profile, displayName: 'Jamie J' } })
    }
    return route.fulfill({ json: profile })
  })
  await page.goto('/profile', { waitUntil: 'networkidle' })
  await page.getByLabel('Display name').fill('Jamie J')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible()
  expect(body.displayName).toBe('Jamie J')
})

test('deleting the account asks for the password and signs out', async ({ page }) => {
  await mockSignedIn(page)
  let deleted = false
  await page.route('**/api/accounts/me', (route) => {
    if (route.request().method() === 'DELETE') {
      deleted = true
      return route.fulfill({ status: 204 })
    }
    return deleted ? route.fulfill({ status: 401, body: '{}' }) : route.fulfill({ json: profile })
  })
  await page.goto('/profile', { waitUntil: 'networkidle' })
  await page.getByRole('button', { name: 'Delete my account' }).click()
  await page.getByRole('dialog').getByLabel('Password').fill('correct horse battery')
  await page.getByTestId('confirm-delete').click()
  await expect(page).toHaveURL(/\/login/)
})
