import type { Page } from '~/utils/feed'
import type { Album, Media, MediaPatch, MediaQuery } from '~/utils/memories'

export interface RegisterMediaInput {
  key: string
  thumbnailKey?: string
  contentType: string
  sizeBytes: number
  caption?: string
  takenAt?: string
  albumId?: string
  width?: number
  height?: number
  durationSeconds?: number
}

export interface AlbumInput {
  title?: string
  description?: string | null
  coverMediaId?: string | null
}

function query(params: Record<string, string | number | boolean | null | undefined>) {
  const search = new URLSearchParams()
  for (const [name, value] of Object.entries(params)) {
    if (value !== null && value !== undefined && value !== '') search.set(name, String(value))
  }
  const text = search.toString()
  return text ? `?${text}` : ''
}

export function useMemoriesApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/memories`
  const mediaPath = (id: string) => `${base}/media/${encodeURIComponent(id)}`
  const albumPath = (id: string) => `${base}/albums/${encodeURIComponent(id)}`

  return {
    listMedia: (filter: MediaQuery, cursor: string | null) =>
      api.get<Page<Media>>(`${base}/media${query({ ...filter, cursor })}`),
    createMedia: (input: RegisterMediaInput) => api.post<Media>(`${base}/media`, { ...input }),
    /** Partial update: keys left out are kept, `null` clears caption or album. */
    updateMedia: (id: string, patch: MediaPatch) => api.put<Media>(mediaPath(id), { ...patch }),
    deleteMedia: (id: string) => api.del<void>(mediaPath(id)),
    requestRemoval: (id: string, reason: string | null) =>
      api.post<void>(`${mediaPath(id)}/removal-request`, reason ? { reason } : {}),
    highlights: () => api.get<Media[]>(`${base}/highlights`),
    listAlbums: (cursor: string | null, limit?: number) =>
      api.get<Page<Album>>(`${base}/albums${query({ cursor, limit })}`),
    getAlbum: (id: string) => api.get<Album>(albumPath(id)),
    createAlbum: (title: string, description: string | null) =>
      api.post<Album>(`${base}/albums`, { title, ...(description ? { description } : {}) }),
    updateAlbum: (id: string, input: AlbumInput) => api.put<Album>(albumPath(id), { ...input }),
    deleteAlbum: (id: string, deleteMedia: boolean) =>
      api.del<void>(`${albumPath(id)}${query({ deleteMedia })}`),
  }
}
