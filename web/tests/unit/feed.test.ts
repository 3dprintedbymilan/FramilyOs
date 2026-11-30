import { describe, expect, it } from 'vitest'
import {
  canDeleteContent,
  canEditContent,
  excerpt,
  feedErrorKey,
  maxImageBytes,
  mergePage,
  reactionFor,
  relativeTime,
  resolveImageType,
  toggleReaction,
  validateImages,
} from '../../app/utils/feed'

const file = (name: string, type: string, size = 1000) => ({ name, type, size })

describe('image validation', () => {
  it('accepts jpeg, png, webp and heic', () => {
    const result = validateImages(0, [file('a.jpg', 'image/jpeg'), file('b.png', 'image/png'), file('c.webp', 'image/webp'), file('d.heic', 'image/heic')])
    expect(result.issues).toEqual([])
    expect(result.accepted.map((item) => item.contentType)).toEqual(['image/jpeg', 'image/png', 'image/webp', 'image/heic'])
  })

  it('rejects other types', () => {
    const result = validateImages(0, [file('a.gif', 'image/gif'), file('b.pdf', 'application/pdf')])
    expect(result.accepted).toEqual([])
    expect(result.issues).toEqual([{ name: 'a.gif', reason: 'type' }, { name: 'b.pdf', reason: 'type' }])
  })

  it('rejects files over 15 MB but allows exactly 15 MB', () => {
    const result = validateImages(0, [file('ok.png', 'image/png', maxImageBytes), file('big.png', 'image/png', maxImageBytes + 1)])
    expect(result.accepted).toHaveLength(1)
    expect(result.issues).toEqual([{ name: 'big.png', reason: 'size' }])
  })

  it('caps the total at four images including existing ones', () => {
    const files = [1, 2, 3].map((n) => file(`${n}.png`, 'image/png'))
    const result = validateImages(2, files)
    expect(result.accepted).toHaveLength(2)
    expect(result.issues).toEqual([{ name: '3.png', reason: 'count' }])
  })

  it('falls back to the extension when the browser reports no type (HEIC)', () => {
    expect(resolveImageType(file('IMG_1.HEIC', ''))).toBe('image/heic')
    expect(resolveImageType(file('IMG_1.heif', 'image/heif'))).toBe('image/heic')
    expect(resolveImageType(file('IMG_1.txt', ''))).toBeNull()
    expect(resolveImageType(file('IMG_1.jpg', 'text/plain'))).toBeNull()
  })

  it('rejects empty files', () => {
    expect(validateImages(0, [file('a.png', 'image/png', 0)]).issues).toHaveLength(1)
  })
})

describe('relativeTime', () => {
  const now = new Date('2026-06-15T12:00:00Z')

  it('formats recent times as now and minutes', () => {
    expect(relativeTime('2026-06-15T11:59:50Z', now, 'en')).toBe('now')
    expect(relativeTime('2026-06-15T11:55:00Z', now, 'en')).toBe('5 minutes ago')
  })

  it('formats hours and days', () => {
    expect(relativeTime('2026-06-15T09:00:00Z', now, 'en')).toBe('3 hours ago')
    expect(relativeTime('2026-06-14T12:00:00Z', now, 'en')).toBe('yesterday')
    expect(relativeTime('2026-06-12T12:00:00Z', now, 'en')).toBe('3 days ago')
  })

  it('is locale aware', () => {
    expect(relativeTime('2026-06-15T11:55:00Z', now, 'nl')).toBe('5 minuten geleden')
  })

  it('falls back to an absolute date after a week', () => {
    expect(relativeTime('2026-05-01T12:00:00Z', now, 'en')).toMatch(/2026/)
  })

  it('returns an empty string for invalid input', () => {
    expect(relativeTime('nope', now, 'en')).toBe('')
  })
})

describe('mergePage', () => {
  const key = (item: { id: string }) => item.id

  it('appends new items and keeps order', () => {
    expect(mergePage([{ id: 'a' }], [{ id: 'b' }, { id: 'c' }], key).map(key)).toEqual(['a', 'b', 'c'])
  })

  it('drops duplicates, including ones inside the incoming page', () => {
    expect(mergePage([{ id: 'a' }, { id: 'b' }], [{ id: 'b' }, { id: 'c' }, { id: 'c' }], key).map(key)).toEqual(['a', 'b', 'c'])
  })

  it('does not mutate the existing list', () => {
    const existing = [{ id: 'a' }]
    mergePage(existing, [{ id: 'b' }], key)
    expect(existing).toHaveLength(1)
  })
})

describe('toggleReaction', () => {
  it('adds a new reaction for me', () => {
    expect(toggleReaction([], '❤️')).toEqual([{ emoji: '❤️', count: 1, reactedByMe: true }])
  })

  it('increments an existing reaction I have not made', () => {
    expect(toggleReaction([{ emoji: '👍', count: 2, reactedByMe: false }], '👍')).toEqual([{ emoji: '👍', count: 3, reactedByMe: true }])
  })

  it('removes my reaction and drops empty ones', () => {
    expect(toggleReaction([{ emoji: '👍', count: 1, reactedByMe: true }], '👍')).toEqual([])
    expect(toggleReaction([{ emoji: '👍', count: 3, reactedByMe: true }], '👍')).toEqual([{ emoji: '👍', count: 2, reactedByMe: false }])
  })

  it('is its own inverse', () => {
    const start = [{ emoji: '👍', count: 2, reactedByMe: false }]
    expect(toggleReaction(toggleReaction(start, '👍'), '👍')).toEqual(start)
  })

  it('does not mutate the input', () => {
    const start = [{ emoji: '👍', count: 2, reactedByMe: false }]
    toggleReaction(start, '👍')
    expect(start[0]!.count).toBe(2)
  })

  it('reactionFor returns a zero reaction for unknown emojis', () => {
    expect(reactionFor([], '🎉')).toEqual({ emoji: '🎉', count: 0, reactedByMe: false })
  })
})

describe('permissions', () => {
  it('lets only the author edit', () => {
    expect(canEditContent('u1', 'u1')).toBe(true)
    expect(canEditContent('u1', 'u2')).toBe(false)
    expect(canEditContent('u1', undefined)).toBe(false)
  })

  it('lets the author or admins and owners delete', () => {
    expect(canDeleteContent('u1', 'u1', 'Member')).toBe(true)
    expect(canDeleteContent('u1', 'u2', 'Member')).toBe(false)
    expect(canDeleteContent('u1', 'u2', 'Admin')).toBe(true)
    expect(canDeleteContent('u1', 'u2', 'Owner')).toBe(true)
  })
})

describe('misc helpers', () => {
  it('excerpt flattens whitespace and truncates', () => {
    expect(excerpt('a\n\n  b')).toBe('a b')
    expect(excerpt('x'.repeat(300), 10)).toBe(`${'x'.repeat(9)}…`)
  })

  it('maps statuses to error keys', () => {
    expect(feedErrorKey(403)).toBe('forbidden')
    expect(feedErrorKey(404)).toBe('notFound')
    expect(feedErrorKey(500)).toBe('generic')
  })
})
