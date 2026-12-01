import { expect, go, image, reloadUntilUnread, test, unique } from './support'

test('feed post with text and image, comment and reaction from a second account, bell updates', async ({ newActor, createSpaceAs, joinSpaceAs }) => {
  const owner = await newActor('Owner')
  const member = await newActor('Member')
  const space = await createSpaceAs(owner)
  await joinSpaceAs(owner, space, member)
  const text = unique('Hello family')

  // owner posts text and a photo (browser -> presigned PUT to storage -> API)
  await go(owner.page, `/spaces/${space.id}/feed`)
  await owner.page.getByLabel('Write a post').fill(text)
  await owner.page.getByTestId('image-input').setInputFiles(image('smoke.png'))
  await expect(owner.page.getByTestId('attachment')).toHaveCount(1)
  await owner.page.getByRole('button', { name: 'Post', exact: true }).click()
  const ownPost = owner.page.getByTestId('post').filter({ hasText: text })
  await expect(ownPost).toBeVisible()
  await expect(ownPost.getByTestId('image-grid').getByRole('img')).toHaveCount(1)

  // member sees it with the image actually downloaded from storage
  await go(member.page, `/spaces/${space.id}/feed`)
  const post = member.page.getByTestId('post').filter({ hasText: text })
  await expect(post).toBeVisible()
  const picture = post.getByTestId('image-grid').getByRole('img')
  await expect(picture).toBeVisible()
  await expect.poll(() => picture.evaluate((element: HTMLImageElement) => element.complete && element.naturalWidth > 0)).toBe(true)

  // member reacts and comments
  const reaction = post.getByRole('button', { name: /^React with ❤️/ })
  await reaction.click()
  await expect(post.getByRole('button', { name: /^React with ❤️, 1 so far/ })).toHaveAttribute('aria-pressed', 'true')
  await post.getByTestId('comments-toggle').click()
  await post.getByLabel('Write a comment').fill('Lovely photo')
  await post.getByTestId('comments').getByRole('button', { name: 'Comment', exact: true }).click()
  await expect(post.getByTestId('comment').filter({ hasText: 'Lovely photo' })).toBeVisible()

  // the reaction and comment are persisted: a reload shows them
  await member.page.reload()
  const reloaded = member.page.getByTestId('post').filter({ hasText: text })
  await expect(reloaded.getByTestId('comments-toggle')).toHaveText('1 comment')
  await expect(reloaded.getByRole('button', { name: /^React with ❤️, 1 so far/ })).toBeVisible()

  // the owner's bell shows the comment (reload instead of waiting for the 60 s poll)
  await reloadUntilUnread(owner.page)
  await owner.page.getByTestId('notification-bell').click()
  await expect(owner.page).toHaveURL(/\/notifications$/)
  const item = owner.page.getByTestId('notification-item').filter({ hasText: member.name })
  await expect(item.first()).toBeVisible()
})
