import { describe, expect, it } from 'vitest'
import {
  aspectRatioOf,
  buildMediaPatch,
  canRequestRemoval,
  clampTakenAt,
  dateInputToIso,
  formatDuration,
  groupByMonth,
  maxVideoBytes,
  monthKey,
  resolveMemoryFile,
  takenAtFor,
  thumbnailSource,
  toDateInput,
  validateMemoryFiles,
  validDimension,
} from '../../app/utils/memories'

describe('groupByMonth', () => {
  const item = (id: string, takenAt: string) => ({ id, takenAt })

  it('groups consecutive items by month and keeps the order', () => {
    const groups = groupByMonth([
      item('a', '2026-05-20T10:00:00Z'),
      item('b', '2026-05-02T10:00:00Z'),
      item('c', '2026-03-31T10:00:00Z'),
      item('d', '2025-12-01T10:00:00Z'),
    ], 'en', 'UTC')
    expect(groups.map((group) => group.key)).toEqual(['2026-05', '2026-03', '2025-12'])
    expect(groups[0]!.items.map((entry) => entry.id)).toEqual(['a', 'b'])
    expect(groups[0]!.label).toBe('May 2026')
  })

  it('formats the heading in the active locale', () => {
    expect(groupByMonth([item('a', '2026-05-20T10:00:00Z')], 'nl', 'UTC')[0]!.label).toBe('mei 2026')
  })

  it('uses the given time zone for the month boundary', () => {
    expect(monthKey('2026-05-31T23:30:00Z', 'UTC')).toBe('2026-05')
    expect(monthKey('2026-05-31T23:30:00Z', 'Europe/Brussels')).toBe('2026-06')
  })

  it('returns no groups for an empty list', () => {
    expect(groupByMonth([], 'en', 'UTC')).toEqual([])
  })
})

describe('file validation', () => {
  const file = (name: string, type: string, size = 1000) => ({ name, type, size })

  it('accepts images and videos and tells them apart', () => {
    const { accepted, issues } = validateMemoryFiles([
      file('a.jpg', 'image/jpeg'),
      file('b.mp4', 'video/mp4'),
      file('c.mov', 'video/quicktime'),
      file('d.webm', 'video/webm'),
      file('e.heic', ''),
    ])
    expect(issues).toEqual([])
    expect(accepted.map((entry) => entry.kind)).toEqual(['Image', 'Video', 'Video', 'Video', 'Image'])
    expect(accepted[4]!.contentType).toBe('image/heic')
  })

  it('falls back to the extension for videos without a type', () => {
    expect(resolveMemoryFile({ name: 'clip.MOV', type: '' })).toEqual({ contentType: 'video/quicktime', kind: 'Video' })
  })

  it('rejects unsupported types and empty files', () => {
    const { accepted, issues } = validateMemoryFiles([file('a.pdf', 'application/pdf'), file('b.png', 'image/png', 0), file('c.gif', 'image/gif')])
    expect(accepted).toEqual([])
    expect(issues.map((issue) => issue.reason)).toEqual(['type', 'type', 'type'])
  })

  it('applies the 15 MB image and 500 MB video limits', () => {
    const { accepted, issues } = validateMemoryFiles([
      file('ok.jpg', 'image/jpeg', 15 * 1024 * 1024),
      file('big.jpg', 'image/jpeg', 15 * 1024 * 1024 + 1),
      file('ok.mp4', 'video/mp4', maxVideoBytes),
      file('big.mp4', 'video/mp4', maxVideoBytes + 1),
    ])
    expect(accepted.map((entry) => entry.file.name)).toEqual(['ok.jpg', 'ok.mp4'])
    expect(issues).toEqual([
      { name: 'big.jpg', reason: 'tooLargeImage' },
      { name: 'big.mp4', reason: 'tooLargeVideo' },
    ])
  })
})

describe('dates', () => {
  it('round-trips a date input through noon local time', () => {
    const iso = dateInputToIso('2024-02-29')
    expect(toDateInput(iso)).toBe('2024-02-29')
    expect(new Date(iso).getHours()).toBe(12)
  })

  it('keeps the original instant when the day did not change', () => {
    const original = new Date(2021, 6, 4, 15, 30, 0).toISOString()
    expect(takenAtFor(original, '2021-07-04')).toBe(original)
    expect(takenAtFor(original, '2021-07-05')).toBe(dateInputToIso('2021-07-05'))
  })

  it('clamps dates more than a day in the future', () => {
    const now = new Date('2026-06-01T12:00:00Z')
    expect(clampTakenAt(new Date('2026-06-01T20:00:00Z'), now).toISOString()).toBe('2026-06-01T20:00:00.000Z')
    expect(clampTakenAt(new Date('2026-07-01T20:00:00Z'), now)).toBe(now)
    expect(clampTakenAt(new Date('invalid'), now)).toBe(now)
  })

  it('formats durations', () => {
    expect(formatDuration(0)).toBe('0:00')
    expect(formatDuration(75)).toBe('1:15')
    expect(formatDuration(3725)).toBe('1:02:05')
    expect(formatDuration(null)).toBe('')
  })
})

describe('buildMediaPatch', () => {
  const original = { caption: 'Sunset', takenAt: new Date(2026, 4, 15, 10, 0, 0).toISOString(), albumId: null as string | null }

  it('is empty when nothing changed', () => {
    expect(buildMediaPatch(original, { caption: 'Sunset', date: '2026-05-15', albumId: null })).toEqual({})
    expect(buildMediaPatch(original, { caption: ' Sunset ' })).toEqual({})
  })

  it('only contains the fields that changed', () => {
    expect(buildMediaPatch(original, { caption: 'Sunrise', date: '2026-05-15' })).toEqual({ caption: 'Sunrise' })
    expect(buildMediaPatch(original, { date: '2026-05-16' })).toEqual({ takenAt: dateInputToIso('2026-05-16') })
    expect(buildMediaPatch(original, { albumId: 'a1' })).toEqual({ albumId: 'a1' })
  })

  it('sends null to clear the caption or the album', () => {
    expect(buildMediaPatch(original, { caption: '   ' })).toEqual({ caption: null })
    expect(buildMediaPatch({ ...original, albumId: 'a1' }, { albumId: null })).toEqual({ albumId: null })
  })

  it('does not clear an already empty caption', () => {
    expect(buildMediaPatch({ ...original, caption: null }, { caption: '' })).toEqual({})
  })
})

describe('media helpers', () => {
  it('falls back to the full image when there is no thumbnail', () => {
    expect(thumbnailSource({ kind: 'Image', url: 'u', thumbnailUrl: null })).toBe('u')
    expect(thumbnailSource({ kind: 'Image', url: 'u', thumbnailUrl: 't' })).toBe('t')
    expect(thumbnailSource({ kind: 'Video', url: 'u', thumbnailUrl: null })).toBeNull()
  })

  it('derives the aspect ratio only from known dimensions', () => {
    expect(aspectRatioOf({ width: 400, height: 300 })).toBe('400 / 300')
    expect(aspectRatioOf({ width: null, height: 300 })).toBeUndefined()
  })

  it('does not offer removal requests on your own uploads', () => {
    const media = { uploadedBy: { userId: 'u1', displayName: 'A', hasAvatar: false } }
    expect(canRequestRemoval(media, 'u1')).toBe(false)
    expect(canRequestRemoval(media, 'u2')).toBe(true)
    expect(canRequestRemoval(media, undefined)).toBe(false)
  })

  it('keeps dimensions inside the API range', () => {
    expect(validDimension(640)).toBe(640)
    expect(validDimension(0)).toBeNull()
    expect(validDimension(20_001)).toBeNull()
    expect(validDimension(null)).toBeNull()
  })
})
