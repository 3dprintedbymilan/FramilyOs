import { expect, go, image, test, unique } from './support'

test('create an album, upload a photo into it and open it in the viewer', async ({ newActor, createSpaceAs, joinSpaceAs }) => {
  const owner = await newActor('Owner')
  const member = await newActor('Member')
  const space = await createSpaceAs(owner)
  await joinSpaceAs(owner, space, member)
  const title = unique('Road trip')

  await go(owner.page, `/spaces/${space.id}/memories?tab=albums`)
  await owner.page.getByTestId('new-album').click()
  await owner.page.getByLabel('Title').fill(title)
  await owner.page.getByTestId('album-save').click()
  await expect(owner.page).toHaveURL(/\/memories\/albums\/[0-9a-f-]{36}$/)
  await expect(owner.page.getByTestId('album-title')).toHaveText(title)
  await expect(owner.page.getByTestId('memories-empty')).toBeVisible()

  // browser -> presigned PUT (thumbnail + original) -> API
  await owner.page.getByTestId('album-add').click()
  await expect(owner.page.getByTestId('uploader')).toBeVisible()
  await owner.page.getByTestId('memory-input').setInputFiles(image('sunset.png'))
  await expect(owner.page.getByTestId('upload-card')).toHaveCount(1)
  await owner.page.getByTestId('upload-start').click()
  await expect(owner.page.getByTestId('upload-summary')).toHaveText('All 1 memories were added.')
  await owner.page.getByTestId('uploader-close').click()
  await expect(owner.page.getByTestId('album-count')).toHaveText('1 memory')

  const tile = owner.page.getByTestId('memory-tile')
  await expect(tile).toHaveCount(1)
  await tile.click()
  await expect(owner.page.getByTestId('viewer')).toBeVisible()
  const viewerImage = owner.page.getByTestId('viewer-image')
  await expect(viewerImage).toBeVisible()
  await expect.poll(() => viewerImage.evaluate((element: HTMLImageElement) => element.complete && element.naturalWidth > 0)).toBe(true)
  await expect(owner.page.getByTestId('viewer')).toContainText(`Added by ${owner.name}`)
  await owner.page.getByTestId('viewer-close').click()
  await expect(owner.page.getByTestId('viewer')).toBeHidden()

  // the second account sees the same photo in the album
  await go(member.page, `/spaces/${space.id}/memories?tab=albums`)
  await member.page.getByTestId('album-card').filter({ hasText: title }).click()
  await expect(member.page.getByTestId('memory-tile')).toHaveCount(1)
  await member.page.getByTestId('memory-tile').click()
  await expect(member.page.getByTestId('viewer-image')).toBeVisible()
})
