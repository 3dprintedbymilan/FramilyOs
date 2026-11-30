import { expect, test } from '@playwright/test'
import { mockSignedIn } from './mockApi'

test.beforeEach(async ({ page }) => {
  await mockSignedIn(page)
})

test('home page renders the shell', async ({ page }) => {
  await page.goto('/', { waitUntil: 'networkidle' })
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Your Framily spaces')
  await expect(page.getByRole('main')).toBeVisible()
})

test('navigation opens a section', async ({ page, isMobile }) => {
  await page.goto('/', { waitUntil: 'networkidle' })
  if (isMobile) {
    await page.getByRole('link', { name: 'Events' }).last().click()
  } else {
    await page.getByRole('navigation', { name: 'Main navigation' }).first().getByRole('link', { name: 'Events' }).click()
  }
  await expect(page).toHaveURL(/\/events$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Events')
})

test('mobile shows bottom navigation with a More menu', async ({ page, isMobile }) => {
  test.skip(!isMobile, 'mobile only')
  await page.goto('/', { waitUntil: 'networkidle' })
  await page.getByTestId('more-button').click()
  await expect(page.getByRole('dialog', { name: 'More' }).getByRole('link', { name: 'Wrapped' })).toBeVisible()
})

test('language can be switched to Dutch', async ({ page }) => {
  await page.goto('/', { waitUntil: 'networkidle' })
  await page.locator('#locale').selectOption('nl')
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Jouw Framily-ruimtes')
})

test('theme toggle switches the data-theme attribute', async ({ page }) => {
  await page.goto('/', { waitUntil: 'networkidle' })
  await page.getByTestId('theme-toggle').click()
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light')
})

test('unknown section returns a not found page', async ({ page }) => {
  const response = await page.goto('/does-not-exist')
  expect(response?.status()).toBe(404)
})
