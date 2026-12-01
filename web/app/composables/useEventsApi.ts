import type { Page } from '~/utils/feed'
import type { Attendee, EventBody, EventItem, RsvpStatus, UpcomingItem } from '~/utils/events'
import type { SpaceMember } from '~/utils/spaces'
import type { FeedAuthor } from '~/utils/feed'

export interface EventListParams {
  cursor?: string | null
  limit?: number
  from?: string
  to?: string
  order?: 'asc' | 'desc'
}

function query(params: EventListParams): string {
  const search = new URLSearchParams()
  if (params.from) search.set('from', params.from)
  if (params.to) search.set('to', params.to)
  if (params.cursor) search.set('cursor', params.cursor)
  if (params.limit) search.set('limit', String(params.limit))
  if (params.order) search.set('order', params.order)
  const text = search.toString()
  return text ? `?${text}` : ''
}

export function useEventsApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}`
  const events = `${base}/events`
  const one = (eventId: string) => `${events}/${encodeURIComponent(eventId)}`

  return {
    list: (params: EventListParams = {}) => api.get<Page<EventItem>>(`${events}${query(params)}`),
    get: (eventId: string) => api.get<EventItem>(one(eventId)),
    create: (body: EventBody) => api.post<EventItem>(events, { ...body }),
    update: (eventId: string, body: EventBody) => api.put<EventItem>(one(eventId), { ...body }),
    remove: (eventId: string) => api.del<void>(one(eventId)),
    setRsvp: (eventId: string, status: RsvpStatus) => api.put<EventItem>(`${one(eventId)}/rsvp`, { status }),
    clearRsvp: (eventId: string) => api.del<void>(`${one(eventId)}/rsvp`),
    attendees: (eventId: string) => api.get<Attendee[]>(`${one(eventId)}/attendees`),
    removeAttendee: (eventId: string, userId: string) => api.del<void>(`${one(eventId)}/attendees/${encodeURIComponent(userId)}`),
    restoreAttendee: (eventId: string, userId: string) => api.post<void>(`${one(eventId)}/attendees/${encodeURIComponent(userId)}/restore`),
    exclusions: (eventId: string) => api.get<FeedAuthor[]>(`${one(eventId)}/exclusions`),
    members: () => api.get<SpaceMember[]>(`${base}/members`),
  }
}

export function useUpcomingEventsApi() {
  const api = useApi()
  return {
    upcoming: (limit = 5) => api.get<UpcomingItem[]>(`/api/events/upcoming?limit=${limit}`),
  }
}
