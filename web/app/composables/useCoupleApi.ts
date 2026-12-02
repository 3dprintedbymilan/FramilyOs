import type { Page } from '~/utils/feed'
import type { CoupleOverview, DateNightIdea, PrivateNote, RelationshipInfo, TimelineEntry } from '~/utils/couple'
import { listOf } from '~/utils/couple'

type EntryBody = { title: string, body: string | null, date: string, kind: string, mediaItemIds: string[] }
type NoteBody = { title: string | null, body: string, visibility: string }
type IdeaBody = { title: string, notes: string | null, location: string | null, estimatedCostCents: number | null }

export function useCoupleApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/couple`
  const at = (kind: string, id: string) => `${base}/${kind}/${encodeURIComponent(id)}`

  return {
    info: () => api.get<RelationshipInfo>(base),
    updateInfo: (body: { startDate: string | null, nickname: string | null }) => api.put<RelationshipInfo>(base, { ...body }),
    overview: () => api.get<CoupleOverview>(`${base}/overview`),
    end: () => api.post<void>(`${base}/end`),

    timeline: (cursor: string | null, limit = 20) => {
      const params = new URLSearchParams({ include: 'milestones', limit: String(limit) })
      if (cursor) params.set('cursor', cursor)
      return api.get<Page<unknown>>(`${base}/timeline?${params.toString()}`)
    },
    createEntry: (body: EntryBody) => api.post<TimelineEntry>(`${base}/timeline`, { ...body }),
    updateEntry: (id: string, body: EntryBody) => api.put<TimelineEntry>(at('timeline', id), { ...body }),
    removeEntry: (id: string) => api.del<void>(at('timeline', id)),

    notes: async () => listOf(await api.get<PrivateNote[] | { items: PrivateNote[] }>(`${base}/notes`)),
    createNote: (body: NoteBody) => api.post<PrivateNote>(`${base}/notes`, { ...body }),
    updateNote: (id: string, body: NoteBody) => api.put<PrivateNote>(at('notes', id), { ...body }),
    removeNote: (id: string) => api.del<void>(at('notes', id)),

    dateNights: async () => listOf(await api.get<DateNightIdea[] | { items: DateNightIdea[] }>(`${base}/date-nights`)),
    createIdea: (body: IdeaBody) => api.post<DateNightIdea>(`${base}/date-nights`, { ...body }),
    updateIdea: (id: string, body: IdeaBody) => api.put<DateNightIdea>(at('date-nights', id), { ...body }),
    removeIdea: (id: string) => api.del<void>(at('date-nights', id)),
    planIdea: (id: string, body: { startsAt: string, timeZone: string, durationMinutes?: number }) => api.post<DateNightIdea>(`${at('date-nights', id)}/plan`, { ...body }),
    doneIdea: (id: string, rating: number | null) => api.post<DateNightIdea>(`${at('date-nights', id)}/done`, rating ? { rating } : {}),
    randomIdea: async () => (await api.get<DateNightIdea | ''>(`${base}/date-nights/random`)) || null,
  }
}
