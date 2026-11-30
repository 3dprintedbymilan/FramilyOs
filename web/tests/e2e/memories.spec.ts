import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { mockSignedIn, profile } from './mockApi'
import { makeSpace, mockSpacesApi } from './mockSpaces'
import { alex, jamie, mockMemoriesApi, newMemoriesMock, seedAlbum, seedMedia } from './mockMemories'
import type { MemoriesMock } from './mockMemories'
import { jpegWithExifDate, makePng } from './testImages'

test.use({ timezoneId: 'Europe/Brussels' })

type Role = 'Owner' | 'Admin' | 'Member'

interface Options {
  role?: Role
  modules?: string[]
  path?: string
  seed?: (mock: MemoriesMock) => void
}

async function open(page: Page, options: Options = {}) {
  const role = options.role ?? 'Member'
  await mockSignedIn(page)
  await mockSpacesApi(page, [makeSpace('s1', 'Beach house', role, options.modules ?? ['feed', 'events', 'memories'])])
  const mock = newMemoriesMock(role)
  options.seed?.(mock)
  await mockMemoriesApi(page, mock)
  await page.goto(options.path ?? '/spaces/s1/memories', { waitUntil: 'networkidle' })
  return mock
}

const tiles = (page: Page) => page.getByTestId('memory-tile')
const viewer = (page: Page) => page.getByTestId('viewer')
const bodies = (mock: MemoriesMock, method: string, path: string) =>
  mock.calls.filter((call) => call.method === method && call.path === path).map((call) => call.body)

function seedMonths(mock: MemoriesMock) {
  for (let day = 1; day <= 20; day += 1) seedMedia(mock, { takenAt: `2026-05-${String(day).padStart(2, '0')}T10:00:00.000Z` })
  for (let day = 1; day <= 25; day += 1) seedMedia(mock, { takenAt: `2026-03-${String(day).padStart(2, '0')}T10:00:00.000Z` })
}

function pngFile(name: string, width = 300, height = 200) {
  return { name, mimeType: 'image/png', buffer: makePng(width, height) }
}

test.describe('timeline', () => {
  test('shows an empty state with the add button', async ({ page }) => {
    await open(page)
    await expect(page.getByTestId('memories-empty')).toContainText('No memories yet')
    await expect(page.getByTestId('add-memories')).toBeVisible()
    await expect(page.getByTestId('tab-timeline')).toHaveAttribute('aria-current', 'page')
  })

  test('shows an error state with retry', async ({ page }) => {
    await mockSignedIn(page)
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    await page.route(/\/api\/spaces\/s1\/memories\/media/, (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' }))
    await page.goto('/spaces/s1/memories', { waitUntil: 'networkidle' })
    await expect(page.getByRole('alert').filter({ hasText: 'Something went wrong' })).toBeVisible()
  })

  test('groups by month and paginates with Load more', async ({ page }) => {
    const mock = await open(page, { seed: seedMonths })
    await expect(tiles(page)).toHaveCount(30)
    const headings = page.getByTestId('month-heading')
    await expect(headings).toHaveText(['May 2026', 'March 2026'])
    await expect(page.getByTestId('month-group').first().getByTestId('memory-tile')).toHaveCount(20)

    await page.getByTestId('load-more').click()
    await expect(tiles(page)).toHaveCount(45)
    await expect(headings).toHaveText(['May 2026', 'March 2026'])
    await expect(page.getByTestId('load-more')).toHaveCount(0)

    const lists = mock.calls.filter((call) => call.method === 'GET' && call.path === 'memories/media')
    expect(lists[0]!.query.limit).toBe('30')
    expect(lists[0]!.query.cursor).toBeUndefined()
    expect(lists[1]!.query.cursor).toBe('30')
  })

  test('keeps natural aspect ratios and never crops', async ({ page, isMobile }) => {
    await open(page, {
      seed: (mock) => {
        seedMedia(mock, { width: 400, height: 300, takenAt: '2026-05-04T10:00:00.000Z' })
        seedMedia(mock, { width: 300, height: 500, takenAt: '2026-05-03T10:00:00.000Z' })
        seedMedia(mock, { width: 640, height: 360, takenAt: '2026-05-02T10:00:00.000Z' })
        seedMedia(mock, { width: 400, height: 400, takenAt: '2026-05-01T10:00:00.000Z' })
      },
    })
    await expect(tiles(page)).toHaveCount(4)
    await expect(page.getByTestId('masonry')).toHaveCSS('column-count', isMobile ? '2' : '4')
    await expect.poll(() => page.$$eval('[data-testid=memory-tile] img', (images) => images.every((image) => (image as HTMLImageElement).naturalWidth > 0))).toBe(true)
    const measured = await page.$$eval('[data-testid=memory-tile] img', (images) => images.map((image) => {
      const element = image as HTMLImageElement
      const box = element.getBoundingClientRect()
      return { fit: getComputedStyle(element).objectFit, natural: element.naturalWidth / element.naturalHeight, rendered: box.width / box.height }
    }))
    expect(measured).toHaveLength(4)
    for (const entry of measured) {
      expect(entry.fit).not.toBe('cover')
      expect(Math.abs(entry.natural - entry.rendered)).toBeLessThan(0.02)
    }
  })

  test('uses the thumbnail when present and falls back to the full image', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedMedia(mock, { id: 'with-thumb', takenAt: '2026-05-02T10:00:00.000Z' })
        seedMedia(mock, { id: 'plain', hasThumbnail: false, takenAt: '2026-05-01T10:00:00.000Z' })
      },
    })
    const images = page.getByTestId('memory-tile').locator('img')
    await expect(images).toHaveCount(2)
    expect(await images.nth(0).getAttribute('src')).toContain('with-thumb-thumb-')
    const fallback = await images.nth(1).getAttribute('src')
    expect(fallback).toContain('plain-400x300')
    expect(fallback).not.toContain('-thumb-')
    await expect(images.first()).toHaveAttribute('loading', 'lazy')
  })

  test('shows video tiles with a play badge and duration', async ({ page }) => {
    await open(page, {
      seed: (mock) => {
        seedMedia(mock, { id: 'clip', kind: 'Video', durationSeconds: 75, takenAt: '2026-05-02T10:00:00.000Z' })
        seedMedia(mock, { id: 'bare', kind: 'Video', durationSeconds: 5, hasThumbnail: false, width: null, height: null, takenAt: '2026-05-01T10:00:00.000Z' })
      },
    })
    const badges = page.getByTestId('video-badge')
    await expect(badges).toHaveCount(2)
    await expect(badges.nth(0)).toHaveText('1:15')
    await expect(badges.nth(1)).toHaveText('0:05')
    await expect(tiles(page).nth(0).getByRole('button')).toHaveAccessibleName(/Open video from .*1:15/)
    await expect(tiles(page).nth(1).locator('img')).toHaveCount(0)
  })

  test('shows the disabled state when the module is off', async ({ page }) => {
    await open(page, { modules: ['feed'] })
    await expect(page.getByTestId('module-disabled')).toBeVisible()
  })

  test('is translated into Dutch', async ({ page }) => {
    await mockSignedIn(page)
    await page.route('**/api/accounts/me', (route) => route.fulfill({ json: { ...profile, locale: 'nl' } }))
    await mockSpacesApi(page, [makeSpace('s1', 'Beach house', 'Member')])
    const mock = newMemoriesMock('Member')
    seedMedia(mock, { takenAt: '2026-05-02T10:00:00.000Z' })
    await mockMemoriesApi(page, mock)
    await page.goto('/spaces/s1/memories', { waitUntil: 'networkidle' })
    await expect(page.getByTestId('month-heading')).toHaveText('mei 2026')
    await expect(page.getByTestId('add-memories')).toHaveText('Herinneringen toevoegen')
  })
})

test.describe('viewer', () => {
  const seedTrio = (mock: MemoriesMock) => {
    seedMedia(mock, { id: 'v1', caption: 'First', takenAt: '2026-05-03T10:00:00.000Z', uploadedBy: alex })
    seedMedia(mock, { id: 'v2', caption: 'Second', takenAt: '2026-05-02T10:00:00.000Z', uploadedBy: jamie })
    seedMedia(mock, { id: 'v3', caption: null, takenAt: '2026-05-01T10:00:00.000Z', uploadedBy: alex })
  }

  test('opens a natural-size image and navigates with buttons, keys and swipes', async ({ page }) => {
    await open(page, { seed: seedTrio })
    await tiles(page).first().getByRole('button').click()
    await expect(viewer(page)).toBeVisible()
    await expect(page.getByTestId('viewer-caption')).toHaveText('First')
    await expect(page.getByTestId('viewer-date')).toHaveText('3 May 2026')
    await expect(viewer(page)).toContainText('Added by Alex')
    await expect(viewer(page)).toContainText('1 of 3')
    await expect(page.getByTestId('viewer-image')).toHaveCSS('object-fit', 'contain')
    await expect(page.getByTestId('viewer-prev')).toBeDisabled()

    await page.getByTestId('viewer-next').click()
    await expect(page.getByTestId('viewer-caption')).toHaveText('Second')
    await page.keyboard.press('ArrowRight')
    await expect(page.getByTestId('viewer-caption')).toHaveText('No caption')
    await expect(page.getByTestId('viewer-next')).toBeDisabled()
    await page.keyboard.press('ArrowLeft')
    await expect(page.getByTestId('viewer-caption')).toHaveText('Second')

    const swipe = (from: number, to: number) => page.evaluate(([start, end]) => {
      const target = document.querySelector('.viewer__stage')!
      const fire = (type: string, x: number) => {
        const touch = new Touch({ identifier: 1, target, clientX: x, clientY: 200 })
        target.dispatchEvent(new TouchEvent(type, { touches: type === 'touchend' ? [] : [touch], changedTouches: [touch], bubbles: true, cancelable: true }))
      }
      fire('touchstart', start!)
      fire('touchend', end!)
    }, [from, to])
    await swipe(300, 100)
    await expect(page.getByTestId('viewer-caption')).toHaveText('No caption')
    await swipe(100, 300)
    await expect(page.getByTestId('viewer-caption')).toHaveText('Second')

    await page.keyboard.press('Escape')
    await expect(viewer(page)).toBeHidden()
    await expect(tiles(page).first().getByRole('button')).toBeFocused()
  })

  test('traps focus inside the dialog', async ({ page }) => {
    await open(page, { seed: seedTrio })
    await tiles(page).first().getByRole('button').click()
    await expect(viewer(page)).toBeVisible()
    for (let press = 0; press < 14; press += 1) {
      await page.keyboard.press('Tab')
      expect(await page.evaluate(() => !!document.activeElement?.closest('dialog'))).toBe(true)
    }
  })

  test('plays videos with native controls', async ({ page }) => {
    await open(page, { seed: (mock) => seedMedia(mock, { id: 'clip', kind: 'Video', caption: 'Beach run', takenAt: '2026-05-02T10:00:00.000Z' }) })
    await tiles(page).first().getByRole('button').click()
    const video = page.getByTestId('viewer-video')
    await expect(video).toBeVisible()
    await expect(video).toHaveAttribute('controls', '')
    await expect(video).toHaveAttribute('playsinline', '')
    await expect(viewer(page).locator('img')).toHaveCount(0)
  })

  test('members only get the actions they are allowed to use', async ({ page }) => {
    await open(page, { seed: seedTrio })
    await tiles(page).nth(0).getByRole('button').click()
    await expect(page.getByTestId('action-removal')).toBeVisible()
    await expect(page.getByTestId('action-edit')).toHaveCount(0)
    await expect(page.getByTestId('action-move')).toHaveCount(0)
    await expect(page.getByTestId('action-delete')).toHaveCount(0)
    await page.getByTestId('viewer-next').click()
    await expect(page.getByTestId('viewer-caption')).toHaveText('Second')
    await expect(page.getByTestId('action-edit')).toBeVisible()
    await expect(page.getByTestId('action-move')).toBeVisible()
    await expect(page.getByTestId('action-delete')).toBeVisible()
    await expect(page.getByTestId('action-removal')).toHaveCount(0)
  })

  test('admins can manage everyone and still request removal', async ({ page }) => {
    await open(page, { role: 'Admin', seed: seedTrio })
    await tiles(page).nth(0).getByRole('button').click()
    await expect(page.getByTestId('action-edit')).toBeVisible()
    await expect(page.getByTestId('action-delete')).toBeVisible()
    await expect(page.getByTestId('action-removal')).toBeVisible()
    await expect(page.getByTestId('action-cover')).toHaveCount(0)
  })

  test('edits caption and date with partial updates', async ({ page }) => {
    const mock = await open(page, { seed: seedTrio })
    await tiles(page).nth(1).getByRole('button').click()
    await page.getByTestId('action-edit').click()
    const form = page.getByTestId('edit-form')
    await expect(form.getByLabel('Caption')).toHaveValue('Second')
    await expect(form.getByLabel('Date taken')).toHaveValue('2026-05-02')

    await form.getByLabel('Caption').fill('Second, edited')
    await form.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByTestId('viewer-message')).toHaveText('Saved.')
    await expect(page.getByTestId('viewer-caption')).toHaveText('Second, edited')
    expect(bodies(mock, 'PUT', 'memories/media/v2')).toEqual([{ caption: 'Second, edited' }])

    await page.getByTestId('action-edit').click()
    await form.getByLabel('Date taken').fill('2026-05-20')
    await form.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByTestId('viewer-date')).toHaveText('20 May 2026')
    const expected = await page.evaluate(() => new Date('2026-05-20T12:00:00').toISOString())
    expect(bodies(mock, 'PUT', 'memories/media/v2')[1]).toEqual({ takenAt: expected })
    await expect(viewer(page)).toContainText('1 of 3')

    await page.getByTestId('action-edit').click()
    await form.getByLabel('Caption').fill('')
    await form.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByTestId('viewer-caption')).toHaveText('No caption')
    expect(bodies(mock, 'PUT', 'memories/media/v2')[2]).toEqual({ caption: null })

    await page.getByTestId('action-edit').click()
    await form.getByRole('button', { name: 'Save' }).click()
    expect(bodies(mock, 'PUT', 'memories/media/v2')).toHaveLength(3)
  })

  test('moves media to an album and back out', async ({ page }) => {
    const mock = await open(page, {
      seed: (data) => {
        seedAlbum(data, { id: 'a1', title: 'Summer trip' })
        seedMedia(data, { id: 'mine', uploadedBy: jamie, takenAt: '2026-05-02T10:00:00.000Z' })
      },
    })
    await tiles(page).first().getByRole('button').click()
    await page.getByTestId('action-move').click()
    const form = page.getByTestId('move-form')
    await form.getByLabel('Album').selectOption({ label: 'Summer trip' })
    await form.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByTestId('viewer-message')).toHaveText('Album updated.')
    expect(bodies(mock, 'PUT', 'memories/media/mine')).toEqual([{ albumId: 'a1' }])
    expect(mock.media[0]!.albumId).toBe('a1')

    await page.getByTestId('action-move').click()
    await expect(form.getByLabel('Album')).toHaveValue('a1')
    await form.getByLabel('Album').selectOption('')
    await form.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByTestId('viewer-message')).toHaveText('Album updated.')
    expect(bodies(mock, 'PUT', 'memories/media/mine')[1]).toEqual({ albumId: null })
  })

  test('deletes after confirmation and moves on to the next item', async ({ page }) => {
    const mock = await open(page, { seed: seedTrio })
    await tiles(page).nth(1).getByRole('button').click()
    await page.getByTestId('action-delete').click()
    await expect(page.getByTestId('delete-confirm')).toContainText('cannot be undone')
    await page.getByTestId('delete-confirm').getByRole('button', { name: 'Cancel' }).click()
    expect(mock.media).toHaveLength(3)

    await page.getByTestId('action-delete').click()
    await page.getByTestId('delete-confirm-button').click()
    await expect.poll(() => mock.media.map((item) => item.id)).toEqual(['v1', 'v3'])
    expect(mock.calls.some((call) => call.method === 'DELETE' && call.path === 'memories/media/v2')).toBe(true)
    await expect(page.getByTestId('viewer-caption')).toHaveText('No caption')
    await page.keyboard.press('Escape')
    await expect(tiles(page)).toHaveCount(2)
  })

  test('shows a clear error when a manage action is forbidden', async ({ page }) => {
    await open(page, { seed: seedTrio })
    await tiles(page).nth(1).getByRole('button').click()
    await page.route(/\/memories\/media\/v2$/, (route) => route.request().method() === 'PUT' ? route.fulfill({ status: 403, contentType: 'application/problem+json', body: '{}' }) : route.fallback())
    await page.getByTestId('action-edit').click()
    await page.getByLabel('Caption').fill('Nope')
    await page.getByTestId('edit-form').getByRole('button', { name: 'Save' }).click()
    await expect(page.getByTestId('viewer-error')).toHaveText('You are not allowed to do that.')
  })

  test('requests removal with an optional reason and handles an existing request', async ({ page }) => {
    const mock = await open(page, { seed: seedTrio })
    await tiles(page).nth(0).getByRole('button').click()

    await page.getByTestId('action-removal').click()
    await page.getByTestId('removal-form').getByLabel('Reason (optional)').fill('I would rather not be in this one')
    await page.getByTestId('removal-form').getByRole('button', { name: 'Send request' }).click()
    await expect(page.getByTestId('viewer-message')).toHaveText('Your request was sent to the uploader and the admins.')
    expect(bodies(mock, 'POST', 'memories/media/v1/removal-request')).toEqual([{ reason: 'I would rather not be in this one' }])

    await page.getByTestId('action-removal').click()
    await page.getByTestId('removal-form').getByRole('button', { name: 'Send request' }).click()
    await expect(page.getByTestId('viewer-error')).toHaveText('You already asked to remove this memory.')
    expect(bodies(mock, 'POST', 'memories/media/v1/removal-request')[1]).toEqual({})
  })
})

test.describe('upload', () => {
  async function openUploader(page: Page, options: Options = {}) {
    const mock = await open(page, options)
    await page.getByTestId('add-memories').click()
    await expect(page.getByTestId('uploader')).toBeVisible()
    return mock
  }

  test('uploads several files with thumbnails, EXIF dates and captions', async ({ page }) => {
    const mock = await openUploader(page, { seed: (data) => seedAlbum(data, { id: 'a1', title: 'Summer trip' }) })
    const input = page.getByTestId('memory-input')
    await expect(input).toHaveAttribute('accept', /video\/mp4/)
    await input.setInputFiles([
      pngFile('sunset.png', 300, 200),
      { name: 'party.jpg', mimeType: 'image/jpeg', buffer: jpegWithExifDate('2021:07:04 15:30:00') },
      { name: 'clip.mp4', mimeType: 'video/mp4', buffer: Buffer.from('not really a video') },
    ])
    const cards = page.getByTestId('upload-card')
    await expect(cards).toHaveCount(3)
    await expect(page.getByTestId('upload-start')).toHaveText('Upload 3')

    const party = cards.filter({ hasText: 'party.jpg' })
    await expect(party.getByLabel('Date taken')).toHaveValue('2021-07-04')
    const sunset = cards.filter({ hasText: 'sunset.png' })
    await sunset.getByLabel('Caption').fill('Golden hour')
    await sunset.getByLabel('Album').selectOption({ label: 'Summer trip' })

    await page.getByTestId('upload-start').click()
    await expect(page.getByTestId('upload-summary')).toHaveText('All 3 memories were added.')
    await expect(page.locator('[data-testid=upload-status][data-status=done]')).toHaveCount(3)

    const registered = bodies(mock, 'POST', 'memories/media') as Record<string, unknown>[]
    expect(registered).toHaveLength(3)
    const byType = (type: string) => registered.find((body) => body.contentType === type)!
    const photo = byType('image/png')
    expect(photo).toMatchObject({ caption: 'Golden hour', albumId: 'a1', width: 300, height: 200 })
    expect(String(photo.thumbnailKey)).toMatch(/^spaces\/s1\//)
    expect(String(photo.key)).toMatch(/^spaces\/s1\/11111111-1111-1111-1111-111111111111\//)
    const exif = byType('image/jpeg')
    expect(exif.takenAt).toBe('2021-07-04T13:30:00.000Z')
    expect(exif.thumbnailKey).toBeUndefined()
    expect(exif.albumId).toBeUndefined()
    const video = byType('video/mp4')
    expect(video.thumbnailKey).toBeUndefined()
    expect(video.width).toBeUndefined()
    expect(video.sizeBytes).toBe('not really a video'.length)

    expect(mock.uploadRequests.filter((request) => request.purpose === 'memory')).toHaveLength(3)
    const thumbRequests = mock.uploadRequests.filter((request) => request.purpose === 'memory-thumbnail')
    expect(thumbRequests).toHaveLength(1)
    expect(thumbRequests[0]!.contentType).toBe('image/jpeg')
    expect(thumbRequests[0]!.sizeBytes).toBeLessThanOrEqual(1024 * 1024)
    for (const put of mock.puts) {
      expect(put.headers['x-ms-blob-type']).toBe('BlockBlob')
      expect(put.headers['content-type']).toMatch(/^(image|video)\//)
    }

    await page.getByTestId('uploader-close').click()
    await expect(page.getByTestId('uploader')).toBeHidden()
    await expect(tiles(page)).toHaveCount(3)
  })

  test('uploads two files at a time and shows progress', async ({ page }) => {
    const mock = await openUploader(page)
    await page.getByTestId('memory-input').setInputFiles([pngFile('a.png'), pngFile('b.png'), pngFile('c.png')])
    await expect(page.getByTestId('upload-card')).toHaveCount(3)
    mock.hold()
    await page.getByTestId('upload-start').click()
    await expect.poll(() => mock.activeMainPuts).toBe(2)
    const status = (name: string) => page.locator(`[data-testid=upload-status][data-status=${name}]`)
    await expect(status('uploading')).toHaveCount(2)
    await expect(status('queued')).toHaveCount(1)
    await expect(page.getByRole('progressbar')).toHaveCount(2)
    await expect(page.getByTestId('upload-summary')).toHaveText('0 of 3 uploaded')
    await expect(page.getByTestId('uploader-close')).toBeDisabled()
    mock.release()
    await expect(page.getByTestId('upload-summary')).toHaveText('All 3 memories were added.')
    expect(mock.maxActiveMainPuts).toBe(2)
  })

  test('keeps going after a failure and retries just the failed file', async ({ page }) => {
    const mock = await openUploader(page)
    await page.getByTestId('memory-input').setInputFiles([pngFile('a.png'), pngFile('b.png'), pngFile('c.png')])
    mock.failMainPuts = 1
    await page.getByTestId('upload-start').click()
    await expect(page.getByTestId('upload-summary')).toHaveText('2 uploaded, 1 failed. Retry the failed ones or close.')
    await expect(page.getByTestId('upload-retry')).toHaveCount(1)
    expect(bodies(mock, 'POST', 'memories/media')).toHaveLength(2)

    await page.getByTestId('upload-retry').click()
    await expect(page.getByTestId('upload-summary')).toHaveText('All 3 memories were added.')
    expect(bodies(mock, 'POST', 'memories/media')).toHaveLength(3)
    await expect(page.getByTestId('upload-retry')).toHaveCount(0)
  })

  test('shows registration problems and retries without uploading again', async ({ page }) => {
    const mock = await openUploader(page)
    await page.getByTestId('memory-input').setInputFiles([pngFile('a.png')])
    let fail = true
    await page.route(/\/api\/spaces\/s1\/memories\/media$/, (route) => {
      if (route.request().method() === 'POST' && fail) {
        fail = false
        return route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' })
      }
      return route.fallback()
    })
    await page.getByTestId('upload-start').click()
    await expect(page.getByRole('alert').filter({ hasText: 'could not be saved' })).toBeVisible()
    const mainPuts = mock.puts.filter((put) => put.purpose === 'memory').length
    await page.getByTestId('upload-retry').click()
    await expect(page.getByTestId('upload-summary')).toHaveText('All 1 memories were added.')
    expect(mock.puts.filter((put) => put.purpose === 'memory')).toHaveLength(mainPuts)
  })

  test('cancels waiting and running uploads', async ({ page }) => {
    const mock = await openUploader(page)
    await page.getByTestId('memory-input').setInputFiles([pngFile('a.png'), pngFile('b.png'), pngFile('c.png')])
    mock.hold()
    await page.getByTestId('upload-start').click()
    await expect.poll(() => mock.activeMainPuts).toBe(2)
    await page.getByTestId('upload-cancel').click()
    await expect(page.locator('[data-testid=upload-status][data-status=ready]')).toHaveCount(3)
    await expect(page.getByTestId('upload-start')).toHaveText('Upload 3')
    await expect(page.getByTestId('uploader-close')).toBeEnabled()
    mock.release()
    expect(bodies(mock, 'POST', 'memories/media')).toHaveLength(0)
  })

  test('validates types and sizes before uploading', async ({ page }) => {
    const mock = await openUploader(page)
    await page.getByTestId('memory-input').setInputFiles([
      { name: 'notes.pdf', mimeType: 'application/pdf', buffer: Buffer.from('x') },
      { name: 'huge.jpg', mimeType: 'image/jpeg', buffer: Buffer.alloc(15 * 1024 * 1024 + 1) },
    ])
    const notices = page.getByTestId('uploader-notices')
    await expect(notices).toContainText('notes.pdf is not a supported photo or video.')
    await expect(notices).toContainText('huge.jpg is larger than 15 MB.')
    await expect(page.getByTestId('upload-card')).toHaveCount(0)
    await expect(page.getByTestId('upload-start')).toBeDisabled()
    expect(mock.uploadRequests).toHaveLength(0)
  })

  test('removes a file before uploading and offers the camera', async ({ page }) => {
    await openUploader(page)
    await expect(page.getByTestId('camera-input')).toHaveAttribute('capture', 'environment')
    await page.getByTestId('memory-input').setInputFiles([pngFile('a.png'), pngFile('b.png')])
    await page.getByRole('button', { name: 'Remove a.png' }).click()
    await expect(page.getByTestId('upload-card')).toHaveCount(1)
    await expect(page.getByTestId('upload-start')).toHaveText('Upload 1')
  })
})

test.describe('albums', () => {
  const seedAlbums = (mock: MemoriesMock) => {
    seedAlbum(mock, { id: 'a1', title: 'Summer trip', description: 'Greece 2026', createdBy: jamie, updatedAt: '2026-05-10T10:00:00.000Z' })
    seedAlbum(mock, { id: 'a2', title: 'Birthday', createdBy: alex, updatedAt: '2026-05-05T10:00:00.000Z' })
    seedMedia(mock, { id: 'p1', albumId: 'a1', width: 300, height: 500, takenAt: '2026-05-03T10:00:00.000Z', caption: 'Cover candidate', uploadedBy: jamie })
    seedMedia(mock, { id: 'p2', albumId: 'a1', takenAt: '2026-05-02T10:00:00.000Z', uploadedBy: alex })
    seedMedia(mock, { id: 'loose', takenAt: '2026-05-01T10:00:00.000Z' })
  }

  test('lists albums with natural covers and counts', async ({ page }) => {
    await open(page, { seed: seedAlbums, path: '/spaces/s1/memories?tab=albums' })
    const cards = page.getByTestId('album-card')
    await expect(cards).toHaveCount(2)
    await expect(cards.nth(0)).toContainText('Summer trip')
    await expect(cards.nth(0)).toContainText('2 memories')
    await expect(cards.nth(1)).toContainText('Birthday')
    await expect(cards.nth(1)).toContainText('0 memories')
    await expect(page.getByTestId('tab-albums')).toHaveAttribute('aria-current', 'page')
    const cover = cards.nth(0).locator('img')
    await expect(cover).toHaveCSS('object-fit', 'contain')
    await expect.poll(() => cover.evaluate((image) => (image as HTMLImageElement).naturalWidth)).toBeGreaterThan(0)
    const ratios = await cover.evaluate((image) => {
      const element = image as HTMLImageElement
      const box = element.getBoundingClientRect()
      return [element.naturalWidth / element.naturalHeight, box.width / box.height]
    })
    expect(Math.abs(ratios[0]! - ratios[1]!)).toBeLessThan(0.02)
  })

  test('switches between the tabs', async ({ page }) => {
    await open(page, { seed: seedAlbums })
    await page.getByTestId('tab-albums').click()
    await expect(page).toHaveURL(/tab=albums/)
    await expect(page.getByTestId('album-grid')).toBeVisible()
    await page.getByTestId('tab-timeline').click()
    await expect(tiles(page)).toHaveCount(3)
  })

  test('shows the empty state and creates an album', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1/memories?tab=albums' })
    await expect(page.getByTestId('albums-empty')).toBeVisible()
    await page.getByTestId('new-album').click()
    await page.getByTestId('album-save').click()
    await expect(page.getByRole('alert').filter({ hasText: 'Give the album a title.' })).toBeVisible()
    await page.getByLabel('Title').fill('Road trip')
    await page.getByLabel('Description (optional)').fill('Two weeks, one van')
    await page.getByTestId('album-save').click()
    await expect(page).toHaveURL(/\/memories\/albums\/a\d+$/)
    await expect(page.getByTestId('album-title')).toHaveText('Road trip')
    await expect(page.getByTestId('album-description')).toHaveText('Two weeks, one van')
    expect(bodies(mock, 'POST', 'memories/albums')).toEqual([{ title: 'Road trip', description: 'Two weeks, one van' }])
    await expect(page.getByTestId('memories-empty')).toContainText('This album is empty')
  })

  test('shows the album with its grid and edits title and description', async ({ page }) => {
    const mock = await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a1' })
    await expect(page.getByTestId('album-title')).toHaveText('Summer trip')
    await expect(page.getByTestId('album-count')).toHaveText('2 memories')
    await expect(tiles(page)).toHaveCount(2)
    expect(mock.calls.find((call) => call.path === 'memories/media')?.query.albumId).toBe('a1')

    await page.getByTestId('album-edit').click()
    await page.getByLabel('Title').fill('Greek summer')
    await page.getByLabel('Description (optional)').fill('')
    await page.getByTestId('album-save').click()
    await expect(page.getByTestId('album-title')).toHaveText('Greek summer')
    await expect(page.getByTestId('album-description')).toHaveCount(0)
    expect(bodies(mock, 'PUT', 'memories/albums/a1')).toEqual([{ title: 'Greek summer', description: null, coverMediaId: null }])
  })

  test('sets the cover from the viewer', async ({ page }) => {
    const mock = await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a1' })
    await tiles(page).first().getByRole('button').click()
    await page.getByTestId('action-cover').click()
    await expect(page.getByTestId('album-notice')).toHaveText('Album cover updated.')
    expect(bodies(mock, 'PUT', 'memories/albums/a1')).toEqual([{ title: 'Summer trip', description: 'Greece 2026', coverMediaId: 'p1' }])
    expect(mock.albums.find((album) => album.id === 'a1')!.coverMediaId).toBe('p1')
  })

  test('adds photos with the album preselected', async ({ page }) => {
    const mock = await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a1' })
    await page.getByTestId('album-add').click()
    await page.getByTestId('memory-input').setInputFiles([pngFile('new.png')])
    await expect(page.getByTestId('upload-card').getByLabel('Album')).toHaveValue('a1')
    await page.getByTestId('upload-start').click()
    await expect(page.getByTestId('upload-summary')).toHaveText('All 1 memories were added.')
    expect((bodies(mock, 'POST', 'memories/media') as { albumId: string }[])[0]!.albumId).toBe('a1')
    await page.getByTestId('uploader-close').click()
    await expect(tiles(page)).toHaveCount(3)
    await expect(page.getByTestId('album-count')).toHaveText('3 memories')
  })

  test('removes media from the album view when it is moved out', async ({ page }) => {
    await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a1' })
    await tiles(page).first().getByRole('button').click()
    await page.getByTestId('action-move').click()
    await page.getByTestId('move-form').getByLabel('Album').selectOption('')
    await page.getByTestId('move-form').getByRole('button', { name: 'Save' }).click()
    await page.keyboard.press('Escape')
    await expect(tiles(page)).toHaveCount(1)
    await expect(page.getByTestId('album-count')).toHaveText('1 memory')
  })

  test('deletes an album and keeps its media', async ({ page }) => {
    const mock = await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a1' })
    await page.getByTestId('album-delete').click()
    await expect(page.getByTestId('delete-keep')).toBeChecked()
    await page.getByTestId('album-delete-confirm').click()
    await expect(page).toHaveURL(/tab=albums/)
    const call = mock.calls.find((entry) => entry.method === 'DELETE' && entry.path === 'memories/albums/a1')!
    expect(call.query.deleteMedia).toBe('false')
    expect(mock.media.map((item) => item.id).sort()).toEqual(['loose', 'p1', 'p2'])
    expect(mock.media.every((item) => item.albumId === null)).toBe(true)
    await expect(page.getByTestId('album-card')).toHaveCount(1)
  })

  test('deletes an album together with its media', async ({ page }) => {
    const mock = await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a1' })
    await page.getByTestId('album-delete').click()
    await page.getByTestId('delete-media').check()
    await page.getByTestId('album-delete-confirm').click()
    await expect(page).toHaveURL(/tab=albums/)
    const call = mock.calls.find((entry) => entry.method === 'DELETE' && entry.path === 'memories/albums/a1')!
    expect(call.query.deleteMedia).toBe('true')
    expect(mock.media.map((item) => item.id)).toEqual(['loose'])
  })

  test('hides album management from members who did not create it', async ({ page }) => {
    await open(page, { seed: seedAlbums, path: '/spaces/s1/memories/albums/a2' })
    await expect(page.getByTestId('album-title')).toHaveText('Birthday')
    await expect(page.getByTestId('album-add')).toBeVisible()
    await expect(page.getByTestId('album-edit')).toHaveCount(0)
    await expect(page.getByTestId('album-delete')).toHaveCount(0)
  })

  test('lets admins manage albums created by others', async ({ page }) => {
    await open(page, { role: 'Admin', seed: seedAlbums, path: '/spaces/s1/memories/albums/a2' })
    await expect(page.getByTestId('album-edit')).toBeVisible()
    await expect(page.getByTestId('album-delete')).toBeVisible()
  })

  test('shows a not found state for an unknown album', async ({ page }) => {
    await open(page, { path: '/spaces/s1/memories/albums/nope' })
    await expect(page.getByTestId('album-not-found')).toBeVisible()
  })
})

test.describe('overview highlights', () => {
  test('shows the highlights strip linking to the timeline', async ({ page, isMobile }) => {
    await open(page, {
      path: '/spaces/s1',
      seed: (mock) => {
        for (let n = 1; n <= 8; n += 1) seedMedia(mock, { id: `h${n}`, width: 300 + n * 20, height: 300, takenAt: `2026-05-${String(10 + n).padStart(2, '0')}T10:00:00.000Z` })
        seedMedia(mock, { id: 'clip', kind: 'Video', takenAt: '2026-06-01T10:00:00.000Z' })
      },
    })
    const strip = page.getByTestId('highlights-strip')
    await expect(strip).toBeVisible()
    await expect(page.getByTestId('highlight')).toHaveCount(6)
    await expect(strip).toHaveCSS('overflow-x', 'auto')
    await expect(page.getByTestId('highlight').first()).toHaveAttribute('href', '/spaces/s1/memories')
    await expect(page.getByTestId('highlights-empty')).toHaveCount(0)
    await expect.poll(() => page.$$eval('[data-testid=highlight] img', (images) => images.every((image) => (image as HTMLImageElement).naturalWidth > 0))).toBe(true)
    const fits = await page.$$eval('[data-testid=highlight] img', (images) => images.map((image) => getComputedStyle(image).objectFit))
    expect(fits.every((fit) => fit !== 'cover')).toBe(true)
    if (isMobile) {
      const peeks = await strip.evaluate((element) => element.scrollWidth > element.clientWidth)
      expect(peeks).toBe(true)
    }
    const pageOverflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(pageOverflow).toBeLessThanOrEqual(0)
    await page.getByTestId('highlight').first().click()
    await expect(page).toHaveURL(/\/spaces\/s1\/memories$/)
  })

  test('keeps the empty text when there are no highlights', async ({ page }) => {
    await open(page, { path: '/spaces/s1' })
    await expect(page.getByTestId('highlights-empty')).toHaveText('Highlights from this space will appear here.')
    await expect(page.getByTestId('highlights-strip')).toHaveCount(0)
  })

  test('falls back to the empty text when highlights cannot load', async ({ page }) => {
    await open(page, { path: '/spaces/s1', seed: (mock) => { mock.failHighlights = true } })
    await expect(page.getByTestId('highlights-empty')).toBeVisible()
  })

  test('does not load highlights when the module is off', async ({ page }) => {
    const mock = await open(page, { path: '/spaces/s1', modules: ['feed'] })
    await expect(page.getByTestId('highlights-empty')).toBeVisible()
    expect(mock.calls.some((call) => call.path === 'memories/highlights')).toBe(false)
  })
})

test.describe('mobile layout at 375px', () => {
  test.use({ viewport: { width: 375, height: 812 } })

  test('has no horizontal scroll and big tap targets', async ({ page }) => {
    await open(page, { seed: seedMonths })
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
    await expect(page.getByTestId('masonry').first()).toHaveCSS('column-count', '2')
    const small = await page.evaluate(() => [...document.querySelectorAll<HTMLElement>('main a, main button')]
      .filter((element) => element.offsetParent !== null)
      .map((element) => ({ name: element.textContent?.trim() || element.getAttribute('aria-label'), rect: element.getBoundingClientRect() }))
      .filter((entry) => entry.rect.height < 43.5 || entry.rect.width < 43.5)
      .map((entry) => entry.name))
    expect(small).toEqual([])
  })

  test('keeps the viewer controls tappable', async ({ page }) => {
    await open(page, { seed: (mock) => seedMedia(mock, { id: 'mine', uploadedBy: jamie, takenAt: '2026-05-02T10:00:00.000Z' }) })
    await tiles(page).first().getByRole('button').click()
    await expect(viewer(page)).toBeVisible()
    const small = await viewer(page).evaluate((root) => [...root.querySelectorAll<HTMLElement>('button')]
      .map((element) => ({ name: element.textContent?.trim() || element.getAttribute('aria-label'), rect: element.getBoundingClientRect() }))
      .filter((entry) => entry.rect.height < 43.5 || entry.rect.width < 43.5)
      .map((entry) => entry.name))
    expect(small).toEqual([])
    const overflow = await viewer(page).evaluate((root) => root.scrollWidth - root.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
  })

  test('keeps the uploader usable with 16px inputs', async ({ page }) => {
    await open(page)
    await page.getByTestId('add-memories').click()
    await page.getByTestId('memory-input').setInputFiles([pngFile('a.png')])
    const card = page.getByTestId('upload-card')
    await expect(card).toBeVisible()
    for (const label of ['Caption', 'Date taken', 'Album']) {
      const size = await card.getByLabel(label).evaluate((element) => parseFloat(getComputedStyle(element).fontSize))
      expect(size).toBeGreaterThanOrEqual(16)
    }
    const overflow = await page.getByTestId('uploader').evaluate((root) => root.scrollWidth - root.clientWidth)
    expect(overflow).toBeLessThanOrEqual(0)
  })

  test('shows only the brand mark and the profile avatar in the top bar', async ({ page }) => {
    await open(page)
    const topbar = page.locator('header.topbar')
    await expect(topbar.getByTestId('topbar-profile')).toBeVisible()
    const name = topbar.locator('.brand__name')
    const box = await name.boundingBox()
    expect(box!.width).toBeLessThanOrEqual(1)
    await expect(topbar.getByTestId('theme-toggle')).toBeHidden()
    await expect(topbar.getByTestId('logout')).toBeHidden()
  })
})
