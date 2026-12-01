import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'
import { makePng } from './testImages'

export { alex, jamie, sam }

type Author = typeof alex

export interface StoredMedia {
  id: string
  albumId: string | null
  kind: 'Image' | 'Video'
  contentType: string
  sizeBytes: number
  width: number | null
  height: number | null
  durationSeconds: number | null
  caption: string | null
  takenAt: string
  uploadedBy: Author
  createdAt: string
  hasThumbnail: boolean
}

export interface StoredAlbum {
  id: string
  title: string
  description: string | null
  coverMediaId: string | null
  createdBy: Author
  createdAt: string
  updatedAt: string
}

export interface MemoriesCall {
  method: string
  path: string
  query: Record<string, string>
  body: unknown
}

export interface MemoriesMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  media: StoredMedia[]
  albums: StoredAlbum[]
  calls: MemoriesCall[]
  uploadRequests: { contentType: string, sizeBytes: number, purpose?: string }[]
  puts: { key: string, purpose: string, size: number, headers: Record<string, string> }[]
  removalRequests: Set<string>
  keyPurposes: Map<string, string>
  failMainPuts: number
  holdMainPuts: boolean
  activeMainPuts: number
  maxActiveMainPuts: number
  failHighlights: boolean
  hold: () => void
  release: () => void
  waitForRelease: () => Promise<void>
}

let counter = 0
const allowedMemoryTypes = ['image/jpeg', 'image/png', 'image/webp', 'image/heic', 'video/mp4', 'video/quicktime', 'video/webm']

export function readUrl(id: string, width: number, height: number, thumb = false) {
  return `https://storage.test/read/${id}${thumb ? '-thumb' : ''}-${width}x${height}.png`
}

export function newMemoriesMock(myRole: MemoriesMock['myRole'] = 'Member', spaceId = 's1'): MemoriesMock {
  let open: () => void = () => undefined
  let gate = Promise.resolve()
  const mock: MemoriesMock = {
    spaceId,
    myRole,
    media: [],
    albums: [],
    calls: [],
    uploadRequests: [],
    puts: [],
    removalRequests: new Set(),
    keyPurposes: new Map(),
    failMainPuts: 0,
    holdMainPuts: false,
    activeMainPuts: 0,
    maxActiveMainPuts: 0,
    failHighlights: false,
    hold: () => {
      mock.holdMainPuts = true
      gate = new Promise<void>((resolve) => {
        open = resolve
      })
    },
    release: () => {
      mock.holdMainPuts = false
      open()
    },
    waitForRelease: () => gate,
  }
  return mock
}

export function seedMedia(mock: MemoriesMock, input: Partial<Omit<StoredMedia, 'id'>> & { id?: string } = {}): StoredMedia {
  counter += 1
  const kind = input.kind ?? 'Image'
  const item: StoredMedia = {
    id: input.id ?? `m${counter}`,
    albumId: input.albumId ?? null,
    kind,
    contentType: input.contentType ?? (kind === 'Video' ? 'video/mp4' : 'image/png'),
    sizeBytes: input.sizeBytes ?? 1000,
    width: input.width === undefined ? 400 : input.width,
    height: input.height === undefined ? 300 : input.height,
    durationSeconds: input.durationSeconds === undefined ? (kind === 'Video' ? 75 : null) : input.durationSeconds,
    caption: input.caption === undefined ? null : input.caption,
    takenAt: input.takenAt ?? '2026-05-15T10:00:00.000Z',
    uploadedBy: input.uploadedBy ?? alex,
    createdAt: input.createdAt ?? '2026-05-16T10:00:00.000Z',
    hasThumbnail: input.hasThumbnail ?? true,
  }
  mock.media.push(item)
  return item
}

export function seedAlbum(mock: MemoriesMock, input: Partial<StoredAlbum> = {}): StoredAlbum {
  counter += 1
  const album: StoredAlbum = {
    id: input.id ?? `a${counter}`,
    title: input.title ?? `Album ${counter}`,
    description: input.description ?? null,
    coverMediaId: input.coverMediaId ?? null,
    createdBy: input.createdBy ?? alex,
    createdAt: input.createdAt ?? '2026-05-01T10:00:00.000Z',
    updatedAt: input.updatedAt ?? '2026-05-01T10:00:00.000Z',
  }
  mock.albums.push(album)
  return album
}

function isAdmin(mock: MemoriesMock) {
  return mock.myRole !== 'Member'
}

function mediaView(mock: MemoriesMock, item: StoredMedia) {
  const width = item.width ?? 320
  const height = item.height ?? 240
  return {
    id: item.id,
    spaceId: mock.spaceId,
    albumId: item.albumId,
    kind: item.kind,
    contentType: item.contentType,
    sizeBytes: item.sizeBytes,
    url: item.kind === 'Video' ? `https://storage.test/read/${item.id}.mp4` : readUrl(item.id, width, height),
    thumbnailUrl: item.hasThumbnail ? readUrl(item.id, width, height, true) : null,
    width: item.width,
    height: item.height,
    durationSeconds: item.durationSeconds,
    caption: item.caption,
    takenAt: item.takenAt,
    uploadedBy: item.uploadedBy,
    createdAt: item.createdAt,
    canManage: item.uploadedBy.userId === profile.id || isAdmin(mock),
  }
}

function albumView(mock: MemoriesMock, album: StoredAlbum) {
  const inAlbum = mock.media.filter((item) => item.albumId === album.id)
  const cover = inAlbum.find((item) => item.id === album.coverMediaId)
    ?? [...inAlbum].filter((item) => item.kind === 'Image').sort((a, b) => b.takenAt.localeCompare(a.takenAt))[0]
  return {
    id: album.id,
    spaceId: mock.spaceId,
    title: album.title,
    description: album.description,
    coverMediaId: album.coverMediaId,
    coverUrl: cover ? readUrl(cover.id, cover.width ?? 320, cover.height ?? 240, cover.hasThumbnail) : null,
    mediaCount: inAlbum.length,
    createdBy: album.createdBy,
    createdAt: album.createdAt,
    updatedAt: album.updatedAt,
    canManage: album.createdBy.userId === profile.id || isAdmin(mock),
  }
}

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  return { items: items.slice(start, start + limit), nextCursor: start + limit < items.length ? String(start + limit) : null }
}

const byTakenAtDesc = (a: StoredMedia, b: StoredMedia) => b.takenAt.localeCompare(a.takenAt) || b.id.localeCompare(a.id)

export async function mockMemoriesApi(page: Page, mock: MemoriesMock = newMemoriesMock()): Promise<MemoriesMock> {
  await page.route('https://storage.test/**', async (route) => {
    const request = route.request()
    const url = new URL(request.url())
    const cors = {
      'access-control-allow-origin': '*',
      'access-control-allow-methods': 'PUT, GET, HEAD, OPTIONS',
      'access-control-allow-headers': '*',
    }
    if (request.method() === 'OPTIONS') return route.fulfill({ status: 204, headers: cors })
    if (request.method() === 'PUT') {
      const key = url.pathname.replace('/upload/', '')
      const purpose = mock.keyPurposes.get(key) ?? 'unknown'
      if (purpose === 'memory') {
        if (mock.failMainPuts > 0) {
          mock.failMainPuts -= 1
          return route.fulfill({ status: 500, headers: cors, body: 'nope' })
        }
        mock.activeMainPuts += 1
        mock.maxActiveMainPuts = Math.max(mock.maxActiveMainPuts, mock.activeMainPuts)
        if (mock.holdMainPuts) await mock.waitForRelease()
        mock.activeMainPuts -= 1
      }
      mock.puts.push({ key, purpose, size: request.postDataBuffer()?.length ?? 0, headers: request.headers() })
      return route.fulfill({ status: 201, headers: cors })
    }
    if (url.pathname.endsWith('.mp4')) return route.fulfill({ status: 200, contentType: 'video/mp4', headers: cors, body: Buffer.from('video') })
    const size = /(\d+)x(\d+)\.png$/.exec(url.pathname)
    return route.fulfill({ status: 200, contentType: 'image/png', headers: cors, body: makePng(Number(size?.[1] ?? 4), Number(size?.[2] ?? 3)) })
  })

  await page.route(/\/api\/spaces\/[^/]+\/(memories|media)(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, area, ...rest] = parts
    const body = request.postData() ? request.postDataJSON() : undefined
    const query = Object.fromEntries(url.searchParams.entries())
    mock.calls.push({ method, path: parts.slice(1).join('/'), query, body })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')

    if (area === 'media') {
      if (rest[0] !== 'upload-url' || method !== 'POST') return problem(route, 404)
      mock.uploadRequests.push({ contentType: body.contentType, sizeBytes: body.sizeBytes, purpose: body.purpose })
      const purpose = body.purpose ?? 'post'
      const allowed = purpose === 'memory'
        ? allowedMemoryTypes
        : purpose === 'memory-thumbnail' ? ['image/jpeg', 'image/webp'] : ['image/jpeg', 'image/png', 'image/webp', 'image/heic']
      if (!allowed.includes(body.contentType)) return problem(route, 400, 'validation', { ContentType: ['Unsupported type.'] })
      counter += 1
      const key = `spaces/${spaceId}/${profile.id}/guid-${counter}`
      mock.keyPurposes.set(key, purpose)
      return route.fulfill({
        json: { url: `https://storage.test/upload/${key}`, key, expiresAt: new Date(Date.now() + 600_000).toISOString(), headers: { 'x-ms-blob-type': 'BlockBlob' } },
      })
    }

    const [resource, id, action] = rest

    if (resource === 'highlights') {
      if (mock.failHighlights) return problem(route, 500)
      const images = mock.media.filter((item) => item.kind === 'Image').sort(byTakenAtDesc).slice(0, 6)
      return route.fulfill({ json: images.map((item) => mediaView(mock, item)) })
    }

    if (resource === 'media' && !id) {
      if (method === 'GET') {
        let list = [...mock.media]
        if (query.albumId) list = list.filter((item) => item.albumId === query.albumId)
        if (query.unfiled === 'true') list = list.filter((item) => item.albumId === null)
        list.sort(byTakenAtDesc)
        if (query.order === 'asc') list.reverse()
        const result = paginate(list, query.cursor ?? null, Number(query.limit ?? 30))
        return route.fulfill({ json: { items: result.items.map((item) => mediaView(mock, item)), nextCursor: result.nextCursor } })
      }
      const keys = mock.puts.map((put) => put.key)
      if (!String(body.key ?? '').startsWith(`spaces/${spaceId}/${profile.id}/`) || !keys.includes(body.key)) {
        return problem(route, 400, 'validation', { Key: ['Unknown upload.'] })
      }
      if (body.thumbnailKey && !keys.includes(body.thumbnailKey)) return problem(route, 400, 'validation', { ThumbnailKey: ['Unknown thumbnail.'] })
      if (!allowedMemoryTypes.includes(body.contentType)) return problem(route, 400, 'validation', { ContentType: ['Unsupported type.'] })
      if (body.takenAt && new Date(body.takenAt).getTime() > Date.now() + 86_400_000) {
        return problem(route, 400, 'validation', { TakenAt: ['The date cannot be in the future.'] })
      }
      if (body.albumId && !mock.albums.some((album) => album.id === body.albumId)) return problem(route, 400, 'validation', { AlbumId: ['Unknown album.'] })
      const item = seedMedia(mock, {
        albumId: body.albumId ?? null,
        kind: String(body.contentType).startsWith('video/') ? 'Video' : 'Image',
        contentType: body.contentType,
        sizeBytes: body.sizeBytes,
        width: body.width ?? null,
        height: body.height ?? null,
        durationSeconds: body.durationSeconds ?? null,
        caption: body.caption ?? null,
        takenAt: body.takenAt ?? new Date().toISOString(),
        uploadedBy: jamie,
        createdAt: new Date().toISOString(),
        hasThumbnail: !!body.thumbnailKey,
      })
      return route.fulfill({ status: 201, json: mediaView(mock, item) })
    }

    if (resource === 'media') {
      const item = mock.media.find((entry) => entry.id === id)
      if (!item) return problem(route, 404, 'not_found')
      if (action === 'removal-request') {
        const token = `${item.id}:${profile.id}`
        if (mock.removalRequests.has(token)) return problem(route, 409, 'already_requested')
        mock.removalRequests.add(token)
        return route.fulfill({ status: 202 })
      }
      if (method === 'GET') return route.fulfill({ json: mediaView(mock, item) })
      const allowed = item.uploadedBy.userId === profile.id || isAdmin(mock)
      if (!allowed) return problem(route, 403, 'forbidden')
      if (method === 'PUT') {
        if ('takenAt' in body && body.takenAt === null) return problem(route, 400, 'validation')
        if ('caption' in body) item.caption = body.caption === null ? null : String(body.caption)
        if ('takenAt' in body && body.takenAt !== null) item.takenAt = body.takenAt
        if ('albumId' in body) {
          if (body.albumId !== null && !mock.albums.some((album) => album.id === body.albumId)) return problem(route, 400, 'validation', { AlbumId: ['Unknown album.'] })
          item.albumId = body.albumId
        }
        return route.fulfill({ json: mediaView(mock, item) })
      }
      mock.media = mock.media.filter((entry) => entry !== item)
      for (const album of mock.albums) if (album.coverMediaId === item.id) album.coverMediaId = null
      return route.fulfill({ status: 204 })
    }

    if (resource === 'albums' && !id) {
      if (method === 'GET') {
        const sorted = [...mock.albums].sort((a, b) => b.updatedAt.localeCompare(a.updatedAt))
        const result = paginate(sorted, query.cursor ?? null, Number(query.limit ?? 20))
        return route.fulfill({ json: { items: result.items.map((album) => albumView(mock, album)), nextCursor: result.nextCursor } })
      }
      const title = String(body.title ?? '').trim()
      if (!title || title.length > 80) return problem(route, 400, 'validation', { Title: ['Title must be 1 to 80 characters.'] })
      const album = seedAlbum(mock, { title, description: body.description ?? null, createdBy: jamie, updatedAt: new Date().toISOString(), createdAt: new Date().toISOString() })
      return route.fulfill({ status: 201, json: albumView(mock, album) })
    }

    if (resource === 'albums') {
      const album = mock.albums.find((entry) => entry.id === id)
      if (!album) return problem(route, 404, 'not_found')
      if (method === 'GET') return route.fulfill({ json: albumView(mock, album) })
      if (album.createdBy.userId !== profile.id && !isAdmin(mock)) return problem(route, 403, 'forbidden')
      if (method === 'PUT') {
        if ('title' in body && (body.title === null || !String(body.title).trim() || String(body.title).trim().length > 80)) {
          return problem(route, 400, 'validation', { Title: ['Title must be 1 to 80 characters.'] })
        }
        if ('takenAt' in body && body.takenAt === null) return problem(route, 400, 'validation')
        if (body.coverMediaId &&!mock.media.some((item) => item.id === body.coverMediaId && item.albumId === album.id)) {
          return problem(route, 400, 'validation', { CoverMediaId: ['Not in this album.'] })
        }
        if ('title' in body) album.title = String(body.title).trim()
        if ('description' in body) album.description = body.description
        if ('coverMediaId' in body) album.coverMediaId = body.coverMediaId
        album.updatedAt = new Date().toISOString()
        return route.fulfill({ json: albumView(mock, album) })
      }
      if (query.deleteMedia === 'true') mock.media = mock.media.filter((item) => item.albumId !== album.id)
      else for (const item of mock.media) if (item.albumId === album.id) item.albumId = null
      mock.albums = mock.albums.filter((entry) => entry !== album)
      return route.fulfill({ status: 204 })
    }

    return problem(route, 404)
  })

  return mock
}
