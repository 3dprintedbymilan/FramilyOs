import { expect, test } from '@playwright/test'
import { mockSignedIn, mockSignedOut } from './mockApi'

test('privacy policy and terms are public and linked from the sign-in page', async ({ page }) => {
  await mockSignedOut(page)
  await page.goto('/login', { waitUntil: 'networkidle' })
  await page.getByTestId('link-privacy').click()
  await expect(page).toHaveURL(/\/privacy$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Privacy policy')
  await expect(page.getByTestId('legal-privacy')).toContainText('Push subscriptions')
  await expect(page.getByTestId('legal-contact')).toBeVisible()
  await page.getByRole('link', { name: 'Terms of use' }).click()
  await expect(page).toHaveURL(/\/terms$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Terms of use')
})

test('registration links to the legal pages', async ({ page }) => {
  await mockSignedOut(page)
  await page.goto('/register', { waitUntil: 'networkidle' })
  await expect(page.getByTestId('link-privacy')).toHaveAttribute('href', '/privacy')
  await expect(page.getByTestId('link-terms')).toHaveAttribute('href', '/terms')
})

test('the privacy policy points to account deletion in the profile', async ({ page }) => {
  await mockSignedIn(page)
  await page.goto('/privacy', { waitUntil: 'networkidle' })
  await page.getByTestId('legal-delete-link').click()
  await expect(page).toHaveURL(/\/profile/)
  await expect(page.getByRole('heading', { name: 'Delete account' })).toBeVisible()
})

test('the profile links to the legal pages and the account deletion', async ({ page }) => {
  await mockSignedIn(page)
  await page.goto('/profile', { waitUntil: 'networkidle' })
  await expect(page.getByTestId('link-privacy')).toBeVisible()
  await expect(page.getByTestId('profile-delete-shortcut')).toBeVisible()
  await page.getByTestId('profile-delete-shortcut').click()
  await expect(page.getByRole('button', { name: 'Delete my account' })).toBeVisible()
})
