import type { Festival } from '~/utils/festivals'

export function useFestivalsApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/festivals`
  const one = (id: string) => `${base}/${encodeURIComponent(id)}`
  const act = (festivalId: string, actId: string) => `${one(festivalId)}/acts/${encodeURIComponent(actId)}`

  return {
    list: () => api.get<unknown>(`${base}?limit=50`),
    get: (id: string) => api.get<Festival>(one(id)),
    create: (body: Record<string, unknown>) => api.post<Festival>(base, body),
    update: (id: string, body: Record<string, unknown>) => api.put<Festival>(one(id), body),
    remove: (id: string) => api.del<void>(one(id)),
    schedule: (id: string, mine = false) => api.get<unknown>(`${one(id)}/schedule?mine=${mine ? 'true' : 'false'}`),
    group: (id: string) => api.get<unknown>(`${one(id)}/group`),
    addAct: (id: string, body: Record<string, unknown>) => api.post<unknown>(`${one(id)}/acts`, body),
    updateAct: (id: string, actId: string, body: Record<string, unknown>) => api.put<unknown>(act(id, actId), body),
    removeAct: (id: string, actId: string) => api.del<void>(act(id, actId)),
    want: (id: string, actId: string) => api.put<unknown>(`${act(id, actId)}/want`),
    unwant: (id: string, actId: string) => api.del<unknown>(`${act(id, actId)}/want`),
  }
}
