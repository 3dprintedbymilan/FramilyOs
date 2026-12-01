import type { Page } from '~/utils/feed'
import type { Poll, PollBody, PollEditBody, PollStatus } from '~/utils/polls'

export function usePollsApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/polls`
  const poll = (id: string) => `${base}/${encodeURIComponent(id)}`

  return {
    list: (status: PollStatus | 'all', cursor?: string | null, limit?: number) => {
      const params = new URLSearchParams({ status })
      if (cursor) params.set('cursor', cursor)
      if (limit) params.set('limit', String(limit))
      return api.get<Page<Poll>>(`${base}?${params.toString()}`)
    },
    get: (id: string) => api.get<Poll>(poll(id)),
    create: (body: PollBody) => api.post<Poll>(base, { ...body }),
    update: (id: string, body: PollEditBody) => api.put<Poll>(poll(id), { ...body }),
    remove: (id: string) => api.del<void>(poll(id)),
    addOption: (id: string, option: { text?: string, date?: string }) => api.post<Poll>(`${poll(id)}/options`, { ...option }),
    removeOption: (id: string, optionId: string) => api.del<Poll>(`${poll(id)}/options/${encodeURIComponent(optionId)}`),
    vote: (id: string, optionIds: string[]) => api.put<Poll>(`${poll(id)}/vote`, { optionIds }),
    clearVote: (id: string) => api.del<Poll>(`${poll(id)}/vote`),
    close: (id: string) => api.post<Poll>(`${poll(id)}/close`),
    reopen: (id: string) => api.post<Poll>(`${poll(id)}/reopen`),
  }
}
