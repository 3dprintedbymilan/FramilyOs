import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'

export const alex = { userId: '22222222-2222-2222-2222-222222222222', displayName: 'Alex', hasAvatar: false }
export const sam = { userId: '33333333-3333-3333-3333-333333333333', displayName: 'Sam', hasAvatar: false }
export const jamie = { userId: profile.id, displayName: profile.displayName, hasAvatar: false }

export const emojis = ['❤️', '😂', '👍', '😮', '😢', '🎉']

type Author = typeof alex

interface Stored {
  id: string
  spaceId: string
  author: Author
  text: string
  imageKeys: string[]
  createdAt: string
  editedAt: string | null
  reactions: Map<string, Set<string>>
}

interface StoredComment {
  id: string
  postId: string
  author: Author
  text: string
  createdAt: string
  editedAt: string | null
  reactions: Map<string, Set<string>>
}

export interface FeedCall {
  method: string
  path: string
  body: unknown
}

export interface StoragePut {
  url: string
  headers: Record<string, string>
  size: number
}

export interface FeedMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  posts: Stored[]
  comments: StoredComment[]
  calls: FeedCall[]
  uploadRequests: { contentType: string, sizeBytes: number }[]
  puts: StoragePut[]
  failNextUpload: boolean
  failNextReaction: boolean
  spaceNames: Record<string, string>
}

const png = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
)

const allowedTypes = ['image/jpeg', 'image/png', 'image/webp', 'image/heic']
let counter = 0

export function seedPost(mock: FeedMock, input: Partial<Pick<Stored, 'id' | 'text' | 'author' | 'imageKeys' | 'createdAt' | 'editedAt' | 'spaceId'>> = {}): Stored {
  counter += 1
  const post: Stored = {
    id: input.id ?? `post-${counter}`,
    spaceId: input.spaceId ?? mock.spaceId,
    author: input.author ?? alex,
    text: input.text ?? `Seed post ${counter}`,
    imageKeys: input.imageKeys ?? [],
    createdAt: input.createdAt ?? new Date(Date.now() - counter * 60_000).toISOString(),
    editedAt: input.editedAt ?? null,
    reactions: new Map(),
  }
  mock.posts.push(post)
  mock.posts.sort((a, b) => b.createdAt.localeCompare(a.createdAt))
  return post
}

export function seedComment(mock: FeedMock, postId: string, input: Partial<Pick<StoredComment, 'id' | 'text' | 'author' | 'createdAt'>> = {}): StoredComment {
  counter += 1
  const comment: StoredComment = {
    id: input.id ?? `comment-${counter}`,
    postId,
    author: input.author ?? alex,
    text: input.text ?? `Seed comment ${counter}`,
    createdAt: input.createdAt ?? new Date(Date.now() - 1_000_000 + counter * 1000).toISOString(),
    editedAt: null,
    reactions: new Map(),
  }
  mock.comments.push(comment)
  return comment
}

export function react(target: { reactions: Map<string, Set<string>> }, emoji: string, userId: string) {
  const users = target.reactions.get(emoji) ?? new Set<string>()
  users.add(userId)
  target.reactions.set(emoji, users)
}

function reactionsView(reactions: Map<string, Set<string>>) {
  return [...reactions.entries()]
    .filter(([, users]) => users.size > 0)
    .map(([emoji, users]) => ({ emoji, count: users.size, reactedByMe: users.has(profile.id) }))
    .sort((a, b) => b.count - a.count || (a.emoji < b.emoji ? -1 : 1))
}

function imageUrl(key: string) {
  return `https://storage.test/read/${key}.png`
}

function postView(mock: FeedMock, post: Stored) {
  return {
    id: post.id,
    spaceId: post.spaceId,
    author: post.author,
    text: post.text,
    images: post.imageKeys.map((key) => ({ key, url: imageUrl(key) })),
    createdAt: post.createdAt,
    editedAt: post.editedAt,
    reactions: reactionsView(post.reactions),
    commentCount: mock.comments.filter((comment) => comment.postId === post.id).length,
  }
}

function commentView(comment: StoredComment) {
  return {
    id: comment.id,
    postId: comment.postId,
    author: comment.author,
    text: comment.text,
    createdAt: comment.createdAt,
    editedAt: comment.editedAt,
    reactions: reactionsView(comment.reactions),
  }
}

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  const slice = items.slice(start, start + limit)
  const next = start + limit < items.length ? String(start + limit) : null
  return { items: slice, nextCursor: next }
}

export function newFeedMock(myRole: FeedMock['myRole'] = 'Member', spaceId = 's1'): FeedMock {
  return {
    spaceId,
    myRole,
    posts: [],
    comments: [],
    calls: [],
    uploadRequests: [],
    puts: [],
    failNextUpload: false,
    failNextReaction: false,
    spaceNames: { [spaceId]: 'Beach house' },
  }
}

export async function mockFeedApi(page: Page, mock: FeedMock = newFeedMock()): Promise<FeedMock> {
  await page.route('https://storage.test/**', async (route) => {
    const request = route.request()
    const cors = {
      'access-control-allow-origin': '*',
      'access-control-allow-methods': 'PUT, GET, HEAD, OPTIONS',
      'access-control-allow-headers': '*',
    }
    if (request.method() === 'OPTIONS') return route.fulfill({ status: 204, headers: cors })
    if (request.method() === 'PUT') {
      if (mock.failNextUpload) {
        mock.failNextUpload = false
        return route.fulfill({ status: 500, headers: cors, body: 'nope' })
      }
      mock.puts.push({ url: request.url(), headers: request.headers(), size: request.postDataBuffer()?.length ?? 0 })
      return route.fulfill({ status: 201, headers: cors })
    }
    return route.fulfill({ status: 200, contentType: 'image/png', headers: cors, body: png })
  })

  await page.route('**/api/feed/updates**', async (route) => {
    const url = new URL(route.request().url())
    const visible = mock.posts.filter((post) => mock.spaceNames[post.spaceId])
    const result = paginate(visible, url.searchParams.get('cursor'), Number(url.searchParams.get('limit') ?? 20))
    return route.fulfill({
      json: { items: result.items.map((post) => ({ post: postView(mock, post), spaceName: mock.spaceNames[post.spaceId] })), nextCursor: result.nextCursor },
    })
  })

  await page.route(/\/api\/spaces\/[^/]+\/(feed|media)\//, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, area, ...rest] = parts
    const body = request.postData() ? request.postDataJSON() : undefined
    mock.calls.push({ method, path: parts.slice(1).join('/'), body })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    const admin = mock.myRole !== 'Member'

    if (area === 'media') {
      if (rest[0] !== 'upload-url' || method !== 'POST') return problem(route, 404)
      mock.uploadRequests.push({ contentType: body.contentType, sizeBytes: body.sizeBytes })
      if (!allowedTypes.includes(body.contentType)) return problem(route, 400, 'validation', { contentType: ['Unsupported type.'] })
      counter += 1
      const key = `spaces/${spaceId}/${profile.id}/guid-${counter}`
      return route.fulfill({
        json: {
          url: `https://storage.test/upload/${key}`,
          key,
          expiresAt: new Date(Date.now() + 600_000).toISOString(),
          headers: { 'x-ms-blob-type': 'BlockBlob' },
        },
      })
    }

    if (rest[0] === 'posts' && rest.length === 1) {
      if (method === 'GET') {
        const result = paginate(mock.posts.filter((post) => post.spaceId === spaceId), url.searchParams.get('cursor'), Number(url.searchParams.get('limit') ?? 20))
        return route.fulfill({ json: { items: result.items.map((post) => postView(mock, post)), nextCursor: result.nextCursor } })
      }
      const text = String(body.text ?? '').trim()
      const keys: string[] = body.imageKeys ?? []
      if (!text && !keys.length) return problem(route, 400, 'validation', { Text: ['Add some text or an image.'] })
      if (text.length > 2000 || keys.length > 4) return problem(route, 400, 'validation')
      const knownKeys = mock.puts.map((put) => new URL(put.url).pathname.replace('/upload/', ''))
      if (keys.some((key) => !key.startsWith(`spaces/${spaceId}/${profile.id}/`) || !knownKeys.includes(key))) {
        return problem(route, 400, 'validation', { ImageKeys: ['Unknown image.'] })
      }
      const post = seedPost(mock, { author: jamie, text, imageKeys: keys, createdAt: new Date().toISOString() })
      return route.fulfill({ status: 201, json: postView(mock, post) })
    }

    if (rest[0] === 'posts') {
      const post = mock.posts.find((item) => item.id === rest[1])
      if (!post) return problem(route, 404, 'not_found')
      if (rest[2] === 'reactions') {
        if (mock.failNextReaction) {
          mock.failNextReaction = false
          return problem(route, 500)
        }
        const emoji = rest[3]!
        if (!emojis.includes(emoji)) return problem(route, 400, 'invalid_emoji')
        const users = post.reactions.get(emoji) ?? new Set<string>()
        if (method === 'PUT') users.add(profile.id)
        else users.delete(profile.id)
        post.reactions.set(emoji, users)
        return route.fulfill({ status: 204 })
      }
      if (rest[2] === 'comments') {
        if (method === 'GET') {
          const own = mock.comments.filter((comment) => comment.postId === post.id)
          const result = paginate(own, url.searchParams.get('cursor'), Number(url.searchParams.get('limit') ?? 20))
          return route.fulfill({ json: { items: result.items.map(commentView), nextCursor: result.nextCursor } })
        }
        const text = String(body.text ?? '').trim()
        if (!text || text.length > 1000) return problem(route, 400, 'validation', { Text: ['Invalid text.'] })
        const comment = seedComment(mock, post.id, { author: jamie, text, createdAt: new Date().toISOString() })
        return route.fulfill({ status: 201, json: commentView(comment) })
      }
      if (method === 'GET') return route.fulfill({ json: postView(mock, post) })
      if (method === 'PUT') {
        if (post.author.userId !== profile.id) return problem(route, 403, 'forbidden')
        post.text = String(body.text ?? '').trim()
        post.editedAt = new Date().toISOString()
        return route.fulfill({ json: postView(mock, post) })
      }
      if (post.author.userId !== profile.id && !admin) return problem(route, 403, 'forbidden')
      mock.posts = mock.posts.filter((item) => item !== post)
      return route.fulfill({ status: 204 })
    }

    if (rest[0] === 'comments') {
      const comment = mock.comments.find((item) => item.id === rest[1])
      if (!comment) return problem(route, 404, 'not_found')
      if (rest[2] === 'reactions') {
        const emoji = rest[3]!
        const users = comment.reactions.get(emoji) ?? new Set<string>()
        if (method === 'PUT') users.add(profile.id)
        else users.delete(profile.id)
        comment.reactions.set(emoji, users)
        return route.fulfill({ status: 204 })
      }
      if (method === 'PUT') {
        if (comment.author.userId !== profile.id) return problem(route, 403, 'forbidden')
        comment.text = String(body.text ?? '').trim()
        comment.editedAt = new Date().toISOString()
        return route.fulfill({ json: commentView(comment) })
      }
      if (comment.author.userId !== profile.id && !admin) return problem(route, 403, 'forbidden')
      mock.comments = mock.comments.filter((item) => item !== comment)
      return route.fulfill({ status: 204 })
    }

    return problem(route, 404)
  })

  return mock
}
