import { expect, go, reloadUntilUnread, test, unique } from './support'

function inDays(days: number) {
  const date = new Date(Date.now() + days * 86_400_000)
  const pad = (value: number) => String(value).padStart(2, '0')
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T18:00`
}

test('create an event, RSVP from a second account, counts and notification update', async ({ newActor, createSpaceAs, joinSpaceAs }) => {
  const owner = await newActor('Owner')
  const member = await newActor('Member')
  const space = await createSpaceAs(owner)
  await joinSpaceAs(owner, space, member)
  const title = unique('Summer BBQ')

  await go(owner.page, `/spaces/${space.id}/events/new`)
  await owner.page.getByLabel('Title', { exact: true }).fill(title)
  await owner.page.getByLabel('Description (optional)').fill('Bring something to share')
  await owner.page.getByLabel('Starts').fill(inDays(30))
  await owner.page.getByLabel('Location (optional)').fill('The garden')
  await owner.page.getByTestId('save-event').click()
  await expect(owner.page).toHaveURL(new RegExp(`/spaces/${space.id}/events/[0-9a-f-]{36}$`))
  await expect(owner.page.getByTestId('event-heading')).toHaveText(title)
  await expect(owner.page.getByTestId('event-location')).toHaveText('The garden')

  // the member finds it in the list and answers
  await go(member.page, `/spaces/${space.id}/events`)
  await member.page.getByTestId('event-card').filter({ hasText: title }).click()
  await expect(member.page.getByTestId('event-heading')).toHaveText(title)
  await member.page.getByTestId('rsvp-going').click()
  await expect(member.page.getByTestId('rsvp-going')).toHaveAttribute('aria-pressed', 'true')
  await expect(member.page.getByTestId('count-going')).toHaveText('1')

  // persisted: the organiser sees the answer after a reload
  await owner.page.reload()
  await expect(owner.page.getByTestId('count-going')).toHaveText('1')
  await expect(owner.page.getByTestId('group-going').getByTestId('attendee')).toContainText(member.name)

  // the member was told about the new event
  await reloadUntilUnread(member.page)
})
