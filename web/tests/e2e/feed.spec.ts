import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, mockFeedApi, newFeedMock, react, sam, seedComment, seedPost } from './mockFeed'
import type { FeedMock } from './mockFeed'

const pixel = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
)

function image(name: string, mimeType = 'image/png', buffer: Buffer = pixel) {
  return { name, mimeType, buffer }
}

async function openFeed(page: Page, role: 'Owner' | 'Admin' | 'Member' = 'Member', seed?: (mock: FeedMock) => void) {
  await mockSignedIn(page)
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role)])
  const mock = newFeedMock(role)
  seed?.(mock)
  await mockFeedApi(page, mock)
  await page.goto('/spaces/s1/feed', { waitUntil: 'networkidle' })
  return mock
}

const posts = (page: Page) => page.getByTestId('post')

test.describe('feed composer', () => {
  test('shows the empty state and posts a text post', async ({ page }) => {
    const mock = await openFeed(page)
    await expect(page.getByTestId('feed-empty')).toBeVisible()
    const post = page.getByRole('button', { name: 'Post', exact: true })
    await expect(post).toBeDisabled()
    await page.getByLabel('Write a post').fill('Hello <b>family</b>\nsecond line')
    await expect(page.locator('#composer-counter')).toHaveText('31 / 2000')
    await post.click()
    await expect(posts(page)).toHaveCount(1)
    const text = posts(page).first().getByTestId('post-text')
    await expect(text).toContainText('<b>family</b>')
    await expect(text).toHaveCSS('white-space', 'pre-wrap')
    await expect(page.getByLabel('Write a post')).toHaveValue('')
    expect(mock.calls.find((call) => call.method === 'POST' && call.path === 'feed/posts')?.body).toEqual({ text: 'Hello <b>family</b>\nsecond line', imageKeys: [] })
  })

  test('blocks posts over 2000 characters', async ({ page }) => {
    await openFeed(page)
    await page.getByLabel('Write a post').fill('x'.repeat(2001))
    await expect(page.locator('#composer-counter')).toHaveText('2001 / 2000')
    await expect(page.getByRole('button', { name: 'Post', exact: true })).toBeDisabled()
  })

  test('uploads images straight to storage, then creates the post with the keys', async ({ page }) => {
    const mock = await openFeed(page)
    await page.getByTestId('image-input').setInputFiles([image('one.png'), image('two.png')])
    await expect(page.getByTestId('attachment')).toHaveCount(2)
    await page.getByRole('button', { name: 'Post', exact: true }).click()
    await expect(posts(page)).toHaveCount(1)
    await expect(posts(page).first().getByTestId('image-grid').getByRole('img')).toHaveCount(2)

    expect(mock.uploadRequests).toEqual([
      { contentType: 'image/png', sizeBytes: pixel.length },
      { contentType: 'image/png', sizeBytes: pixel.length },
    ])
    expect(mock.puts).toHaveLength(2)
    for (const put of mock.puts) {
      expect(put.headers['x-ms-blob-type']).toBe('BlockBlob')
      expect(put.headers['content-type']).toBe('image/png')
      expect(put.size).toBe(pixel.length)
    }
    const create = mock.calls.find((call) => call.method === 'POST' && call.path === 'feed/posts')
    const keys = (create?.body as { imageKeys: string[] }).imageKeys
    expect(keys).toHaveLength(2)
    expect(keys[0]).toMatch(/^spaces\/s1\/11111111-1111-1111-1111-111111111111\//)
  })

  test('removes a preview before posting', async ({ page }) => {
    await openFeed(page)
    await page.getByTestId('image-input').setInputFiles([image('one.png'), image('two.png')])
    await page.getByRole('button', { name: 'Remove photo one.png' }).click()
    await expect(page.getByTestId('attachment')).toHaveCount(1)
    await expect(page.getByTestId('attachment')).toContainText('two.png')
  })

  test('validates image count, type and size on the client', async ({ page }) => {
    const mock = await openFeed(page)
    const input = page.getByTestId('image-input')
    await input.setInputFiles([1, 2, 3, 4, 5].map((n) => image(`p${n}.png`)))
    await expect(page.getByTestId('attachment')).toHaveCount(4)
    await expect(page.getByTestId('composer-notices')).toContainText('You can add up to 4 photos')
    await expect(page.getByRole('button', { name: 'Add photos' })).toBeDisabled()
    await page.getByRole('button', { name: 'Remove photo p1.png' }).click()
    await input.setInputFiles([image('notes.pdf', 'application/pdf')])
    await expect(page.getByTestId('composer-notices')).toContainText('notes.pdf is not a supported photo')
    await input.setInputFiles([image('big.png', 'image/png', Buffer.alloc(15 * 1024 * 1024 + 1))])
    await expect(page.getByTestId('composer-notices')).toContainText('big.png is larger than 15 MB')
    await expect(page.getByTestId('attachment')).toHaveCount(3)
    expect(mock.uploadRequests).toHaveLength(0)
  })

  test('shows an upload error and retries without creating a post first', async ({ page }) => {
    const mock = await openFeed(page)
    mock.failNextUpload = true
    await page.getByTestId('image-input').setInputFiles([image('one.png')])
    await page.getByRole('button', { name: 'Post', exact: true }).click()
    await expect(page.getByRole('alert').filter({ hasText: 'Could not upload one.png.' })).toBeVisible()
    expect(mock.calls.some((call) => call.method === 'POST' && call.path === 'feed/posts')).toBe(false)
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(posts(page)).toHaveCount(1)
    expect(mock.puts).toHaveLength(1)
  })
})

test.describe('feed list', () => {
  test('paginates with a load more button', async ({ page }) => {
    await openFeed(page, 'Member', (mock) => {
      for (let n = 1; n <= 25; n += 1) seedPost(mock, { text: `Post number ${n}` })
    })
    await expect(posts(page)).toHaveCount(20)
    await expect(posts(page).first()).toContainText('Post number 1')
    await page.getByTestId('load-more').click()
    await expect(posts(page)).toHaveCount(25)
    await expect(page.getByTestId('load-more')).toHaveCount(0)
  })

  test('shows an error state and recovers on retry', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    const mock = newFeedMock('Member')
    seedPost(mock, { text: 'Recovered post' })
    let failures = 2
    await mockFeedApi(page, mock)
    await page.route(/\/api\/spaces\/s1\/feed\/posts(\?|$)/, (route) => {
      if (failures > 0 && route.request().method() === 'GET') {
        failures -= 1
        return route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' })
      }
      return route.fallback()
    })
    await page.goto('/spaces/s1/feed', { waitUntil: 'networkidle' })
    await expect(page.getByText('Something went wrong')).toBeVisible()
    await page.getByRole('button', { name: 'Try again' }).click()
    await expect(page.getByText('Recovered post')).toBeVisible()
  })

  test('shows the module disabled state', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member', ['events'])])
    await page.goto('/spaces/s1/feed', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('opens photos in a keyboard operable lightbox', async ({ page }) => {
    await openFeed(page, 'Member', (mock) => {
      seedPost(mock, { text: 'Photos', imageKeys: ['k1', 'k2', 'k3'] })
    })
    const grid = page.getByTestId('image-grid')
    await expect(grid.getByRole('button')).toHaveCount(3)
    await grid.getByRole('button', { name: 'Open photo 2 of 3' }).click()
    const lightbox = page.getByTestId('lightbox')
    await expect(lightbox).toBeVisible()
    await expect(lightbox).toContainText('2 of 3')
    await page.keyboard.press('ArrowRight')
    await expect(lightbox).toContainText('3 of 3')
    await page.keyboard.press('Escape')
    await expect(lightbox).toBeHidden()
    await expect(grid.getByRole('button', { name: 'Open photo 2 of 3' })).toBeFocused()
  })
})

test.describe('reactions', () => {
  test('toggles a reaction with an optimistic update', async ({ page }) => {
    const mock = await openFeed(page, 'Member', (m) => {
      const post = seedPost(m, { text: 'React to me' })
      react(post, '❤️', alex.userId)
    })
    const heart = posts(page).first().getByRole('button', { name: /React with ❤️/ })
    await expect(heart).toHaveAttribute('aria-pressed', 'false')
    await expect(heart).toContainText('1')
    await heart.click()
    await expect(heart).toHaveAttribute('aria-pressed', 'true')
    await expect(heart).toContainText('2')
    expect(mock.calls.some((call) => call.method === 'PUT' && call.path.endsWith(`reactions/❤️`))).toBe(true)
    await heart.click()
    await expect(heart).toHaveAttribute('aria-pressed', 'false')
    await expect(heart).toContainText('1')
    expect(mock.calls.some((call) => call.method === 'DELETE' && call.path.endsWith(`reactions/❤️`))).toBe(true)
  })

  test('rolls back when the server rejects the reaction', async ({ page }) => {
    const mock = await openFeed(page, 'Member', (m) => {
      seedPost(m, { text: 'React to me' })
    })
    mock.failNextReaction = true
    const party = posts(page).first().getByRole('button', { name: 'React with 🎉' })
    await party.click()
    await expect(posts(page).first().getByRole('alert')).toBeVisible()
    await expect(party).toHaveAttribute('aria-pressed', 'false')
  })
})

test.describe('comments', () => {
  test('creates, edits and deletes a comment', async ({ page }) => {
    await openFeed(page, 'Member', (mock) => {
      const post = seedPost(mock, { text: 'Talk about it' })
      seedComment(mock, post.id, { text: 'First!', author: alex })
    })
    const post = posts(page).first()
    const toggle = post.getByTestId('comments-toggle')
    await expect(toggle).toHaveText('1 comment')
    await toggle.click()
    await expect(toggle).toHaveAttribute('aria-expanded', 'true')
    await expect(post.getByTestId('comment')).toHaveCount(1)
    await expect(post.getByTestId('comment').first().getByRole('button', { name: 'Delete' })).toHaveCount(0)

    await post.getByLabel('Write a comment').fill('Nice one')
    await post.getByRole('button', { name: 'Comment', exact: true }).click()
    await expect(post.getByTestId('comment')).toHaveCount(2)
    await expect(toggle).toHaveText('2 comments')

    const mine = post.getByTestId('comment').nth(1)
    await mine.getByRole('button', { name: 'React with 👍' }).click()
    await expect(mine.getByRole('button', { name: /React with 👍/ })).toHaveAttribute('aria-pressed', 'true')

    await mine.getByRole('button', { name: 'Edit' }).click()
    await mine.getByLabel('Edit your comment').fill('Nice one, really')
    await mine.getByRole('button', { name: 'Save' }).click()
    await expect(mine).toContainText('Nice one, really')
    await expect(mine).toContainText('(edited)')

    await mine.getByRole('button', { name: 'Delete' }).click()
    await page.getByTestId('confirm-delete-comment').click()
    await expect(post.getByTestId('comment')).toHaveCount(1)
    await expect(toggle).toHaveText('1 comment')
  })

  test('admins can delete comments of others', async ({ page }) => {
    await openFeed(page, 'Admin', (mock) => {
      const post = seedPost(mock, { text: 'Moderate' })
      seedComment(mock, post.id, { text: 'Rude comment', author: sam })
    })
    await posts(page).first().getByTestId('comments-toggle').click()
    const comment = posts(page).first().getByTestId('comment')
    await expect(comment.getByRole('button', { name: 'Edit' })).toHaveCount(0)
    await comment.getByRole('button', { name: 'Delete' }).click()
    await page.getByTestId('confirm-delete-comment').click()
    await expect(comment).toHaveCount(0)
  })
})

test.describe('editing and deleting posts', () => {
  test('edits an own post inline', async ({ page }) => {
    const mock = await openFeed(page, 'Member', (m) => {
      seedPost(m, { text: 'Typo here', author: jamie })
    })
    const post = posts(page).first()
    await expect(post.getByTestId('edited-marker')).toHaveCount(0)
    await post.getByRole('button', { name: 'Edit' }).click()
    await expect(post.getByLabel('Edit your post')).toBeFocused()
    await post.getByLabel('Edit your post').fill('Fixed it')
    await post.getByRole('button', { name: 'Save' }).click()
    await expect(post.getByTestId('post-text')).toHaveText('Fixed it')
    await expect(post.getByTestId('edited-marker')).toBeVisible()
    expect(mock.calls.find((call) => call.method === 'PUT' && call.path.startsWith('feed/posts/'))?.body).toEqual({ text: 'Fixed it' })
  })

  test('deletes an own post after confirming', async ({ page }) => {
    const mock = await openFeed(page, 'Member', (m) => {
      seedPost(m, { text: 'Regret this', author: jamie })
    })
    const post = posts(page).first()
    await post.getByRole('button', { name: 'Delete' }).click()
    const dialog = page.getByRole('dialog')
    await expect(dialog).toContainText('Delete this post?')
    await dialog.getByRole('button', { name: 'Cancel' }).click()
    await expect(posts(page)).toHaveCount(1)
    await post.getByRole('button', { name: 'Delete' }).click()
    await page.getByTestId('confirm-delete-post').click()
    await expect(posts(page)).toHaveCount(0)
    await expect(page.getByTestId('feed-empty')).toBeVisible()
    expect(mock.posts).toHaveLength(0)
  })

  test('lets an admin delete another member post but not edit it', async ({ page }) => {
    const mock = await openFeed(page, 'Admin', (m) => {
      seedPost(m, { text: 'Not mine', author: alex })
    })
    const post = posts(page).first()
    await expect(post.getByRole('button', { name: 'Edit' })).toHaveCount(0)
    await post.getByRole('button', { name: 'Delete' }).click()
    await page.getByTestId('confirm-delete-post').click()
    await expect(posts(page)).toHaveCount(0)
    expect(mock.posts).toHaveLength(0)
  })

  test('hides edit and delete on posts of others for plain members', async ({ page }) => {
    await openFeed(page, 'Member', (m) => {
      seedPost(m, { id: 'theirs', text: 'Their post', author: alex })
      seedPost(m, { id: 'mine', text: 'My post', author: jamie })
    })
    await expect(posts(page)).toHaveCount(2)
    const theirs = posts(page).filter({ hasText: 'Their post' })
    const mine = posts(page).filter({ hasText: 'My post' })
    await expect(theirs.getByRole('button', { name: 'Delete' })).toHaveCount(0)
    await expect(theirs.getByRole('button', { name: 'Edit' })).toHaveCount(0)
    await expect(mine.getByRole('button', { name: 'Delete' })).toHaveCount(1)
    await expect(mine.getByRole('button', { name: 'Edit' })).toHaveCount(1)
  })

  test('handles a 403 from the server gracefully', async ({ page }) => {
    const mock = await openFeed(page, 'Member', (m) => {
      seedPost(m, { text: 'Mine', author: jamie })
    })
    mock.myRole = 'Member'
    mock.posts[0]!.author = alex
    await posts(page).first().getByRole('button', { name: 'Delete' }).click()
    await page.getByTestId('confirm-delete-post').click()
    await expect(posts(page).first().getByRole('alert')).toContainText('not allowed')
    await expect(posts(page)).toHaveCount(1)
  })
})

test.describe('home updates tab', () => {
  test('shows recent posts with a link to the space feed and loads more', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    const mock = newFeedMock('Member')
    for (let n = 1; n <= 22; n += 1) seedPost(mock, { text: `Update ${n}`, imageKeys: n === 1 ? ['k1', 'k2'] : [] })
    react(mock.posts[0]!, '🎉', alex.userId)
    seedComment(mock, mock.posts[0]!.id)
    await mockFeedApi(page, mock)
    await page.goto('/', { waitUntil: 'networkidle' })
    await page.getByRole('tab', { name: 'Updates' }).click()
    const cards = page.getByTestId('update-card')
    await expect(cards).toHaveCount(20)
    await expect(cards.first()).toContainText('Update 1')
    await expect(cards.first()).toContainText('Alex')
    await expect(cards.first().locator('img')).toHaveCount(1)
    await expect(cards.first()).toContainText('1 comment')
    await page.getByTestId('load-more').click()
    await expect(cards).toHaveCount(22)
    await cards.first().getByRole('link', { name: /Open the feed of Beach house/ }).click()
    await expect(page).toHaveURL(/\/spaces\/s1\/feed$/)
  })
})
