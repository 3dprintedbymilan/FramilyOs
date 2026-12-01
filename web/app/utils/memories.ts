import { allowedImageTypes, maxImageBytes, resolveImageType } from './feed'
import type { FeedAuthor, FileLike } from './feed'

export const maxVideoBytes = 500 * 1024 * 1024
export const maxMemoryImageBytes = maxImageBytes
export const maxCaptionLength = 500
export const maxAlbumTitleLength = 80
export const maxAlbumDescriptionLength = 500
export const maxRemovalReasonLength = 300
export const maxThumbnailEdge = 640
export const maxThumbnailBytes = 1024 * 1024
export const uploadConcurrency = 2
export const timelinePageSize = 30

export const memoryImageTypes = allowedImageTypes
export const memoryVideoTypes = ['video/mp4', 'video/quicktime', 'video/webm'] as const
export const memoryAccept = 'image/jpeg,image/png,image/webp,image/heic,image/heif,video/mp4,video/quicktime,video/webm,.heic,.heif,.mp4,.mov,.webm'

export type MediaKind = 'Image' | 'Video'

export interface Media {
  id: string
  spaceId: string
  albumId: string | null
  kind: MediaKind
  contentType: string
  sizeBytes: number
  url: string
  thumbnailUrl: string | null
  width: number | null
  height: number | null
  durationSeconds: number | null
  caption: string | null
  takenAt: string
  uploadedBy: FeedAuthor
  createdAt: string
  canManage: boolean
}

export interface Album {
  id: string
  spaceId: string
  title: string
  description: string | null
  coverMediaId: string | null
  coverUrl: string | null
  mediaCount: number
  createdBy: FeedAuthor
  createdAt: string
  updatedAt: string
  canManage: boolean
}

export interface MediaPatch {
  caption?: string | null
  takenAt?: string
  albumId?: string | null
}

export interface MediaQuery {
  albumId?: string
  unfiled?: boolean
  from?: string
  to?: string
  order?: 'asc' | 'desc'
  limit?: number
}

const videoExtensions: Record<string, string> = {
  mp4: 'video/mp4',
  m4v: 'video/mp4',
  mov: 'video/quicktime',
  webm: 'video/webm',
}

export interface ResolvedMemoryFile {
  contentType: string
  kind: MediaKind
}

export function resolveMemoryFile(file: Pick<FileLike, 'name' | 'type'>): ResolvedMemoryFile | null {
  const declared = file.type.toLowerCase()
  if ((memoryVideoTypes as readonly string[]).includes(declared)) return { contentType: declared, kind: 'Video' }
  if (!declared) {
    const extension = file.name.split('.').pop()?.toLowerCase() ?? ''
    const video = videoExtensions[extension]
    if (video) return { contentType: video, kind: 'Video' }
  }
  const image = resolveImageType(file)
  return image ? { contentType: image, kind: 'Image' } : null
}

export type MemoryIssueReason = 'type' | 'tooLargeImage' | 'tooLargeVideo'

export interface MemoryIssue {
  name: string
  reason: MemoryIssueReason
}

export interface MemoryValidation<T extends FileLike> {
  accepted: { file: T, contentType: string, kind: MediaKind }[]
  issues: MemoryIssue[]
}

export function validateMemoryFiles<T extends FileLike>(files: readonly T[]): MemoryValidation<T> {
  const accepted: MemoryValidation<T>['accepted'] = []
  const issues: MemoryIssue[] = []
  for (const file of files) {
    const resolved = resolveMemoryFile(file)
    if (!resolved || file.size <= 0) {
      issues.push({ name: file.name, reason: 'type' })
    }
    else if (resolved.kind === 'Image' && file.size > maxMemoryImageBytes) {
      issues.push({ name: file.name, reason: 'tooLargeImage' })
    }
    else if (resolved.kind === 'Video' && file.size > maxVideoBytes) {
      issues.push({ name: file.name, reason: 'tooLargeVideo' })
    }
    else {
      accepted.push({ file, ...resolved })
    }
  }
  return { accepted, issues }
}

export interface MonthGroup<T> {
  key: string
  label: string
  items: T[]
}

export function monthKey(iso: string, timeZone?: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return 'unknown'
  const parts = new Intl.DateTimeFormat('en-US', { year: 'numeric', month: '2-digit', timeZone }).formatToParts(date)
  const year = parts.find((part) => part.type === 'year')?.value ?? '0000'
  const month = parts.find((part) => part.type === 'month')?.value ?? '00'
  return `${year}-${month}`
}

export function groupByMonth<T extends { takenAt: string }>(items: readonly T[], locale: string, timeZone?: string): MonthGroup<T>[] {
  const groups: MonthGroup<T>[] = []
  const byKey = new Map<string, MonthGroup<T>>()
  for (const item of items) {
    const key = monthKey(item.takenAt, timeZone)
    let group = byKey.get(key)
    if (!group) {
      const date = new Date(item.takenAt)
      const label = Number.isNaN(date.getTime())
        ? ''
        : new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric', timeZone }).format(date)
      group = { key, label, items: [] }
      byKey.set(key, group)
      groups.push(group)
    }
    group.items.push(item)
  }
  return groups
}

export function formatTakenAt(iso: string, locale: string, timeZone?: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return ''
  return new Intl.DateTimeFormat(locale, { dateStyle: 'long', timeZone }).format(date)
}

export function formatDuration(totalSeconds: number | null | undefined): string {
  if (totalSeconds === null || totalSeconds === undefined || !Number.isFinite(totalSeconds) || totalSeconds < 0) return ''
  const seconds = Math.round(totalSeconds)
  const hours = Math.floor(seconds / 3600)
  const minutes = Math.floor((seconds % 3600) / 60)
  const rest = String(seconds % 60).padStart(2, '0')
  return hours > 0 ? `${hours}:${String(minutes).padStart(2, '0')}:${rest}` : `${minutes}:${rest}`
}

function pad(value: number): string {
  return String(value).padStart(2, '0')
}

export function toDateInput(iso: string | Date): string {
  const date = typeof iso === 'string' ? new Date(iso) : iso
  if (Number.isNaN(date.getTime())) return ''
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

export function dateInputToIso(value: string): string {
  return new Date(`${value}T12:00:00`).toISOString()
}

export function takenAtFor(originalIso: string, dateInput: string): string {
  if (!dateInput || dateInput === toDateInput(originalIso)) return originalIso
  return dateInputToIso(dateInput)
}

export function clampTakenAt(candidate: Date, now: Date = new Date()): Date {
  const limit = now.getTime() + 86_400_000
  return candidate.getTime() > limit || Number.isNaN(candidate.getTime()) ? now : candidate
}

export function buildMediaPatch(
  original: Pick<Media, 'caption' | 'takenAt' | 'albumId'>,
  next: { caption?: string, date?: string, albumId?: string | null },
): MediaPatch {
  const patch: MediaPatch = {}
  if (next.caption !== undefined) {
    const caption = next.caption.trim()
    if (caption !== (original.caption ?? '')) patch.caption = caption === '' ? null : caption
  }
  if (next.date && next.date !== toDateInput(original.takenAt)) patch.takenAt = dateInputToIso(next.date)
  if (next.albumId !== undefined && next.albumId !== original.albumId) patch.albumId = next.albumId
  return patch
}

export function thumbnailSource(media: Pick<Media, 'kind' | 'url' | 'thumbnailUrl'>): string | null {
  return media.thumbnailUrl ?? (media.kind === 'Image' ? media.url : null)
}

export function aspectRatioOf(media: Pick<Media, 'width' | 'height'>): string | undefined {
  return media.width && media.height ? `${media.width} / ${media.height}` : undefined
}

export function canRequestRemoval(media: Pick<Media, 'uploadedBy'>, myId: string | undefined): boolean {
  return !!myId && media.uploadedBy.userId !== myId
}

export function validDimension(value: number | null | undefined): number | null {
  if (value === null || value === undefined) return null
  const rounded = Math.round(value)
  return rounded >= 1 && rounded <= 20_000 ? rounded : null
}

export function memoryErrorKey(status: number): 'forbidden' | 'notFound' | 'generic' {
  if (status === 403) return 'forbidden'
  if (status === 404) return 'notFound'
  return 'generic'
}
