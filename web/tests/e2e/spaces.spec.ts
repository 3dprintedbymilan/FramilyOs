import { expect, test } from '@playwright/test'
import { mockSignedIn, mockSignedOut } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'

test.describe('home', () => {
  test('shows greeting, tabs and an empty state without spaces', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [])
    await page.goto('/', { waitUntil: 'networkidle' })
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Hi, Jamie')
    await expect(page.getByRole('tab', { name: 'Spaces' })).toBeVisible()
    await expect(page.getByText('No spaces yet')).toBeVisible()
    await page.getByRole('tab', { name: 'Updates' }).click()
    await expect(page.getByText('No updates yet')).toBeVisible()
    await page.getByRole('tab', { name: 'Notifications' }).click()
    await expect(page.getByText('No notifications')).toBeVisible()
  })

  test('lists space cards with member count and initials', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Owner'), makeSpace('s2', 'Book club', 'Member')])
    await page.goto('/', { waitUntil: 'networkidle' })
    const cards = page.getByTestId('space-card')
    await expect(cards).toHaveCount(2)
    await expect(cards.first()).toContainText('Beach house')
    await expect(cards.first()).toContainText('3 members')
    await expect(cards.first().getByRole('img')).toHaveCount(3)
    await cards.first().click()
    await expect(page).toHaveURL(/\/spaces\/s1$/)
  })
})

test('create a space', async ({ page }) => {
  await mockSignedIn(page)
  const mock = await mockSpacesApi(page, [])
  await page.goto('/spaces/new', { waitUntil: 'networkidle' })
  await page.getByLabel('Name').fill('Our flat')
  await page.getByRole('radio', { name: /Couple/ }).check()
  await page.getByLabel('Description (optional)').fill('Home sweet home')
  await page.getByRole('button', { name: 'Create space' }).click()
  await expect(page).toHaveURL(/\/spaces\/new-space$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Our flat')
  const post = mock.calls.find((call) => call.method === 'POST' && call.path === '')
  expect(post?.body).toMatchObject({ name: 'Our flat', type: 'Couple', description: 'Home sweet home' })
})

test('create a space shows server validation', async ({ page }) => {
  await mockSignedIn(page)
  await page.route('**/api/spaces', (route) =>
    route.request().method() === 'POST'
      ? route.fulfill({ status: 400, contentType: 'application/problem+json', body: JSON.stringify({ errors: { Name: ['Name is required.'] } }) })
      : route.fulfill({ json: [] }))
  await page.goto('/spaces/new', { waitUntil: 'networkidle' })
  await page.getByRole('button', { name: 'Create space' }).click()
  await expect(page.getByText('Name is required.')).toBeVisible()
})

test('overview only shows enabled modules', async ({ page }) => {
  await mockSignedIn(page)
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed', 'games'])])
  await page.goto('/spaces/s1', { waitUntil: 'networkidle' })
  const tiles = page.getByTestId('module-tile')
  await expect(tiles).toHaveCount(2)
  await expect(tiles.nth(0)).toHaveText('Feed')
  await expect(tiles.nth(1)).toHaveText('Games')
  await expect(page.getByTestId('member-count')).toHaveText('3 members')
  await tiles.nth(1).click()
  await expect(page).toHaveURL(/\/spaces\/s1\/games$/, { timeout: 20_000 })
  await expect(page.getByText('Coming soon')).toBeVisible()
})

test('a disabled module shows it is turned off', async ({ page }) => {
  await mockSignedIn(page)
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['feed'])])
  await page.goto('/spaces/s1/games', { waitUntil: 'networkidle' })
  await expect(page.getByTestId('module-disabled')).toBeVisible()
})

test('non-member sees a friendly not found state', async ({ page }) => {
  await mockSignedIn(page)
  await mockSpacesApi(page, [])
  await page.goto('/spaces/unknown', { waitUntil: 'networkidle' })
  await expect(page.getByTestId('space-not-found')).toContainText('Space not found')
})

test.describe('members', () => {
  test('owner can change roles, transfer and remove', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Owner')])
    await page.goto('/spaces/s1/members', { waitUntil: 'networkidle' })
    const rows = page.getByTestId('member-row')
    await expect(rows).toHaveCount(3)
    const sam = rows.filter({ hasText: 'Sam' })
    await expect(sam.getByText('Admin', { exact: true })).toBeVisible()
    await sam.getByRole('button', { name: 'Make member' }).click()
    await expect(sam.getByRole('button', { name: 'Make admin' })).toBeVisible()
    expect(mock.calls.some((call) => call.path.endsWith('/role') && JSON.stringify(call.body) === '{"role":"Member"}')).toBe(true)

    const alex = rows.filter({ hasText: 'Alex' })
    await alex.getByRole('button', { name: 'Remove' }).click()
    await page.getByTestId('confirm-action').click()
    await expect(rows).toHaveCount(2)

    await expect(page.getByTestId('transfer-first')).toBeVisible()
    await sam.getByRole('button', { name: 'Transfer ownership' }).click()
    await page.getByTestId('confirm-action').click()
    await expect(sam.getByText('Owner', { exact: true })).toBeVisible()
    await expect(page.getByTestId('leave')).toBeVisible()
  })

  test('admin can only remove plain members', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Admin')])
    await page.goto('/spaces/s1/members', { waitUntil: 'networkidle' })
    const rows = page.getByTestId('member-row')
    await expect(rows).toHaveCount(3)
    await expect(rows.filter({ hasText: 'Sam' }).getByRole('button', { name: 'Remove' })).toBeVisible()
    await expect(rows.filter({ hasText: 'Alex' }).getByRole('button')).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Make admin' })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Transfer ownership' })).toHaveCount(0)
  })

  test('member has no management actions but can leave', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    await page.goto('/spaces/s1/members', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('member-row')).toHaveCount(3)
    await expect(page.getByTestId('member-row').getByRole('button')).toHaveCount(0)
    await page.getByTestId('leave').click()
    await page.getByTestId('confirm-action').click()
    await expect(page).toHaveURL(/\/spaces$/)
    expect(mock.calls.some((call) => call.path === 's1/leave' && call.method === 'POST')).toBe(true)
  })
})

test.describe('settings', () => {
  test('admin toggles a module', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Admin', ['feed'])])
    await page.goto('/spaces/s1/settings', { waitUntil: 'networkidle' })
    const toggle = page.getByTestId('module-toggle-polls')
    await expect(toggle).not.toBeChecked()
    await toggle.check()
    await expect.poll(() => mock.calls.some((call) => call.method === 'PUT' && call.path === 's1/modules/polls' && JSON.stringify(call.body) === '{"enabled":true}')).toBe(true)
    await page.goto('/spaces/s1', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('module-tile')).toHaveCount(2)
  })

  test('member sees read-only settings', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    await page.goto('/spaces/s1/settings', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('settings-readonly')).toBeVisible()
    await expect(page.getByTestId('module-toggle-feed')).toHaveCount(0)
  })

  test('admin edits the details', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Admin')])
    await page.goto('/spaces/s1/settings', { waitUntil: 'networkidle' })
    await page.getByLabel('Name').fill('Lake house')
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible()
    expect(mock.calls.find((call) => call.method === 'PUT' && call.path === 's1')?.body).toMatchObject({ name: 'Lake house' })
  })

  test('creating an invitation shows the link once and can be revoked', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Owner')])
    await page.goto('/spaces/s1/settings', { waitUntil: 'networkidle' })
    await page.getByLabel(/Number of uses/).fill('5')
    await page.getByLabel(/Valid for days/).fill('3')
    await page.getByRole('button', { name: 'Create invitation' }).click()
    await expect(page.getByTestId('new-invite').locator('input')).toHaveValue('https://framily.test/join/secretcode')
    await expect(page.getByRole('button', { name: 'Copy link' })).toBeVisible()
    expect(mock.calls.find((call) => call.method === 'POST' && call.path === 's1/invites')?.body).toEqual({ maxUses: 5, expiresInDays: 3 })

    await expect(page.getByTestId('invite-row')).toHaveCount(1)
    await expect(page.getByTestId('invite-row')).not.toContainText('secretcode')

    await page.reload({ waitUntil: 'networkidle' })
    await expect(page.getByTestId('new-invite')).toHaveCount(0)
    await expect(page.locator('body')).not.toContainText('secretcode')

    await page.getByTestId('invite-row').getByRole('button', { name: 'Revoke' }).click()
    await expect(page.getByTestId('invite-row').getByText('Revoked')).toBeVisible()
  })
})

test.describe('join', () => {
  const preview = { spaceName: 'Beach house', type: 'Friends', memberCount: 4, inviterDisplayName: 'Alex' }

  test('signed out visitors see the preview and sign in or register', async ({ page }) => {
    await mockSignedOut(page)
    const mock = await mockSpacesApi(page, [])
    mock.invitePreview = { status: 200, body: preview }
    await page.goto('/join/abc123', { waitUntil: 'networkidle' })
    await expect(page).toHaveURL(/\/join\/abc123$/)
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Join Beach house')
    await expect(page.getByText('Alex invited you.')).toBeVisible()
    await expect(page.getByRole('link', { name: 'Sign in' })).toHaveAttribute('href', /\/login\?redirect=(%2F|\/)join(%2F|\/)abc123/)
    await expect(page.getByRole('link', { name: 'Create account' })).toHaveAttribute('href', '/register?invite=abc123')
  })

  test('signed in users join and land in the space', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    mock.invitePreview = { status: 200, body: preview }
    await page.goto('/join/abc123', { waitUntil: 'networkidle' })
    await page.getByRole('button', { name: 'Join this space' }).click()
    await expect(page).toHaveURL(/\/spaces\/s1$/)
    expect(mock.calls.some((call) => call.method === 'POST' && call.path === 'invites/abc123/join')).toBe(true)
  })

  test('invalid invitations show a clear message', async ({ page }) => {
    await mockSignedOut(page)
    await mockSpacesApi(page, [])
    await page.goto('/join/nope', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('invite-invalid')).toContainText('This invitation is not valid')
  })

  test('a full space explains why joining failed', async ({ page }) => {
    await mockSignedIn(page)
    const mock = await mockSpacesApi(page, [])
    mock.invitePreview = { status: 200, body: preview, joinStatus: 409, joinBody: { code: 'space_full' } }
    await page.goto('/join/abc123', { waitUntil: 'networkidle' })
    await page.getByRole('button', { name: 'Join this space' }).click()
    await expect(page.getByTestId('join-error')).toContainText('This space is full')
  })
})
