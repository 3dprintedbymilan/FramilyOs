import { expect, go, password, test, unique } from './support'

test('owner invites a second person who registers with the link and joins the space', async ({ newActor, createSpaceAs, browser }) => {
  const owner = await newActor('Owner')
  const space = await createSpaceAs(owner)

  await go(owner.page, `/spaces/${space.id}/settings`)
  // registering with the code consumes a use and the join page then rejects a used-up code (see docs/smoke-tests.md, known issues), so allow two uses
  await owner.page.getByLabel(/Number of uses/).fill('5')
  await owner.page.getByRole('button', { name: 'Create invitation' }).click()
  const link = await owner.page.getByTestId('new-invite').locator('input').inputValue()
  expect(link).toMatch(/\/join\/[^/]+$/)
  const joinPath = new URL(link).pathname

  const guestContext = await browser.newContext()
  try {
    const guest = await guestContext.newPage()
    const guestName = unique('Guest')
    await go(guest, joinPath)
    await expect(guest.getByRole('heading', { level: 1 })).toContainText(space.name)
    await guest.getByRole('link', { name: 'Create account' }).click()
    await expect(guest.getByLabel('Invitation code')).not.toHaveValue('')
    await guest.getByLabel('Display name').fill(guestName)
    await guest.getByLabel('Email').fill(`${guestName}@smoke.test`.toLowerCase())
    await guest.getByLabel(/Password/).fill(password)
    await guest.getByRole('button', { name: 'Create account' }).click()
    await expect(guest).toHaveURL(new RegExp(`/spaces/${space.id}$`))

    await go(guest, joinPath)
    await expect(guest.getByTestId('already-member')).toBeVisible()
    await guest.getByTestId('join').click()
    await expect(guest).toHaveURL(new RegExp(`/spaces/${space.id}$`))
    await expect(guest.getByRole('heading', { level: 1 })).toHaveText(space.name)
    await expect(guest.getByTestId('member-count')).toHaveText('2 members')

    await go(guest, `/spaces/${space.id}/members`)
    await expect(guest.getByTestId('member-row')).toHaveCount(2)

    // the owner sees the new member in the roster
    await go(owner.page, `/spaces/${space.id}/members`)
    await expect(owner.page.getByTestId('member-row').filter({ hasText: guestName })).toBeVisible()
  }
  finally {
    await guestContext.close()
  }
})

test('a member cannot manage the space', async ({ newActor, createSpaceAs, joinSpaceAs }) => {
  const owner = await newActor('Owner')
  const member = await newActor('Member')
  const space = await createSpaceAs(owner)
  await joinSpaceAs(owner, space, member)

  await go(member.page, `/spaces/${space.id}/settings`)
  await expect(member.page.getByTestId('settings-readonly')).toBeVisible()
})
