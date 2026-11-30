import { isAdminOrOwner } from './spaces'
import type { SpaceRole } from './spaces'

export const reactionEmojis = ['❤️', '😂', '👍', '😮', '😢', '🎉'] as const
export type ReactionEmoji = (typeof reactionEmojis)[number]

export const maxPostLength = 2000
export const maxCommentLength = 1000
export const maxImages = 4
export const maxImageBytes = 15 * 1024 * 1024
export const allowedImageTypes = ['image/jpeg', 'image/png', 'image/webp', 'image/heic'] as const

export interface FeedAuthor {
  userId: string
  displayName: string
  hasAvatar: boolean
}

export interface ImageRef {
  key: string
  url: string
}

export interface Reaction {
  emoji: string
  count: number
  reactedByMe: boolean
}

export interface Post {
  id: string
  spaceId: string
  author: FeedAuthor
  text: string
  images: ImageRef[]
  createdAt: string
  editedAt: string | null
  reactions: Reaction[]
  commentCount: number
}

export interface PostComment {
  id: string
  postId: string
  author: FeedAuthor
  text: string
  createdAt: string
  editedAt: string | null
  reactions: Reaction[]
}

export interface Page<T> {
  items: T[]
  nextCursor: string | null
}

export interface UpdateItem {
  post: Post
  spaceName: string
}

export interface UploadUrlResponse {
  url: string
  key: string
  expiresAt: string
  headers: Record<string, string>
}

export interface FileLike {
  name: string
  type: string
  size: number
}

const extensionTypes: Record<string, string> = {
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  png: 'image/png',
  webp: 'image/webp',
  heic: 'image/heic',
  heif: 'image/heic',
}

export function resolveImageType(file: Pick<FileLike, 'name' | 'type'>): string | null {
  const declared = file.type.toLowerCase()
  if (declared === 'image/heif') return 'image/heic'
  if ((allowedImageTypes as readonly string[]).includes(declared)) return declared
  if (declared) return null
  const extension = file.name.split('.').pop()?.toLowerCase() ?? ''
  return extensionTypes[extension] ?? null
}

export type ImageIssueReason = 'type' | 'size' | 'count'

export interface ImageIssue {
  name: string
  reason: ImageIssueReason
}

export interface ImageValidation<T extends FileLike> {
  accepted: { file: T, contentType: string }[]
  issues: ImageIssue[]
}

export function validateImages<T extends FileLike>(existingCount: number, files: readonly T[]): ImageValidation<T> {
  const accepted: { file: T, contentType: string }[] = []
  const issues: ImageIssue[] = []
  for (const file of files) {
    const contentType = resolveImageType(file)
    if (!contentType) {
      issues.push({ name: file.name, reason: 'type' })
    }
    else if (file.size > maxImageBytes) {
      issues.push({ name: file.name, reason: 'size' })
    }
    else if (file.size <= 0) {
      issues.push({ name: file.name, reason: 'type' })
    }
    else if (existingCount + accepted.length >= maxImages) {
      issues.push({ name: file.name, reason: 'count' })
    }
    else {
      accepted.push({ file, contentType })
    }
  }
  return { accepted, issues }
}

export function relativeTime(value: string | Date, now: Date, locale: string): string {
  const then = typeof value === 'string' ? new Date(value) : value
  if (Number.isNaN(then.getTime())) return ''
  const seconds = Math.round((then.getTime() - now.getTime()) / 1000)
  const abs = Math.abs(seconds)
  const formatter = new Intl.RelativeTimeFormat(locale, { numeric: 'auto' })
  if (abs < 60) return formatter.format(0, 'second')
  if (abs < 3600) return formatter.format(Math.trunc(seconds / 60), 'minute')
  if (abs < 86_400) return formatter.format(Math.trunc(seconds / 3600), 'hour')
  if (abs < 7 * 86_400) return formatter.format(Math.trunc(seconds / 86_400), 'day')
  return new Intl.DateTimeFormat(locale, { dateStyle: 'medium' }).format(then)
}

export function mergePage<T>(existing: readonly T[], incoming: readonly T[], keyOf: (item: T) => string): T[] {
  const seen = new Set(existing.map(keyOf))
  const merged = [...existing]
  for (const item of incoming) {
    const key = keyOf(item)
    if (seen.has(key)) continue
    seen.add(key)
    merged.push(item)
  }
  return merged
}

export function toggleReaction(reactions: readonly Reaction[], emoji: string): Reaction[] {
  const current = reactions.find((reaction) => reaction.emoji === emoji)
  let next: Reaction[]
  if (!current) {
    next = [...reactions, { emoji, count: 1, reactedByMe: true }]
  }
  else if (current.reactedByMe) {
    next = reactions
      .map((reaction) => (reaction.emoji === emoji ? { ...reaction, count: reaction.count - 1, reactedByMe: false } : reaction))
      .filter((reaction) => reaction.count > 0)
  }
  else {
    next = reactions.map((reaction) => (reaction.emoji === emoji ? { ...reaction, count: reaction.count + 1, reactedByMe: true } : reaction))
  }
  return next.sort((a, b) => b.count - a.count || (a.emoji < b.emoji ? -1 : a.emoji > b.emoji ? 1 : 0))
}

export function reactionFor(reactions: readonly Reaction[], emoji: string): Reaction {
  return reactions.find((reaction) => reaction.emoji === emoji) ?? { emoji, count: 0, reactedByMe: false }
}

export function canEditContent(authorId: string, myId: string | undefined): boolean {
  return !!myId && authorId === myId
}

export function canDeleteContent(authorId: string, myId: string | undefined, role: SpaceRole): boolean {
  return canEditContent(authorId, myId) || isAdminOrOwner(role)
}

export function excerpt(text: string, max = 140): string {
  const flat = text.replace(/\s+/g, ' ').trim()
  const chars = Array.from(flat)
  return chars.length <= max ? flat : `${chars.slice(0, max - 1).join('').trimEnd()}…`
}

export function feedErrorKey(status: number): 'forbidden' | 'notFound' | 'generic' {
  if (status === 403) return 'forbidden'
  if (status === 404) return 'notFound'
  return 'generic'
}
