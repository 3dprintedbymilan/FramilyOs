import { expect, go, password, test, unique } from './support'

test('register with the bootstrap invite, sign out, sign in again, create a space', async ({ page, isMobile }) => {
  const name = unique('Robin')
  const email = `${name}@smoke.test`.toLowerCase()

  await go(page, '/register')
  await page.getByLabel('Invitation code').fill(process.env.SMOKE_BOOTSTRAP_CODE ?? 'smoke-bootstrap-code')
  await page.getByLabel('Display name').fill(name)
  await page.getByLabel('Email').fill(email)
  await page.getByLabel(/Password/).fill(password)
  await page.getByRole('button', { name: 'Create account' }).click()
  await expect(page).toHaveURL(/\/$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`Hi, ${name}`)

  // sign out: phones reach it through the profile avatar, desktop through the top bar
  if (isMobile) {
    await page.getByTestId('topbar-profile').click()
    await page.getByRole('main').getByRole('button', { name: 'Sign out' }).click()
  }
  else {
    await page.getByTestId('logout').click()
  }
  await expect(page).toHaveURL(/\/login/)

  // signed out visitors are bounced from protected pages
  await go(page, '/spaces')
  await expect(page).toHaveURL(/\/login/)

  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill('wrong password here')
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('alert')).toContainText('Email or password is incorrect.')

  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/spaces$/, { timeout: 20_000 })
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Spaces')

  const spaceName = unique('Our flat')
  await go(page, '/spaces/new')
  await page.getByLabel('Name').fill(spaceName)
  await page.getByRole('radio', { name: /Couple/ }).check()
  await page.getByRole('button', { name: 'Create space' }).click()
  await expect(page).toHaveURL(/\/spaces\/[0-9a-f-]{36}$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(spaceName)

  await go(page, '/')
  await page.getByRole('tab', { name: 'Spaces' }).click()
  await expect(page.getByTestId('space-card').filter({ hasText: spaceName })).toBeVisible()
})

test('registration is refused without a valid invitation code', async ({ page }) => {
  await go(page, '/register')
  await page.getByLabel('Invitation code').fill('not-a-real-code')
  await page.getByLabel('Display name').fill('Nobody')
  await page.getByLabel('Email').fill(`${unique('nobody')}@smoke.test`)
  await page.getByLabel(/Password/).fill(password)
  await page.getByRole('button', { name: 'Create account' }).click()
  await expect(page).toHaveURL(/\/register/)
  await expect(page.locator('form [role="alert"], form .field__error, form [id$="-error"]').first()).toBeVisible()
})
