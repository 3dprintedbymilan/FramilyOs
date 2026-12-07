import type { Page } from '~/utils/feed'
import type { ItemBody, ListBody, ListDetail, ListItem, ListKind, ListSummary } from '~/utils/lists'
import type { SpaceMember } from '~/utils/spaces'

export function useListsApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}/lists`
  const list = (id: string) => `${base}/${encodeURIComponent(id)}`
  const item = (listId: string, itemId: string) => `${list(listId)}/items/${encodeURIComponent(itemId)}`

  return {
    list: (options: { kind?: ListKind | null, archived?: boolean, cursor?: string | null, limit?: number } = {}) => {
      const params = new URLSearchParams({ archived: String(!!options.archived) })
      if (options.kind) params.set('kind', options.kind)
      if (options.cursor) params.set('cursor', options.cursor)
      if (options.limit) params.set('limit', String(options.limit))
      return api.get<Page<ListSummary>>(`${base}?${params.toString()}`)
    },
    get: (id: string) => api.get<ListDetail>(list(id)),
    create: (body: ListBody) => api.post<ListSummary>(base, { ...body }),
    update: (id: string, body: { title: string, description: string | null }) => api.put<ListSummary>(list(id), { ...body }),
    archive: (id: string) => api.post<ListSummary>(`${list(id)}/archive`),
    unarchive: (id: string) => api.post<ListSummary>(`${list(id)}/unarchive`),
    remove: (id: string) => api.del<void>(list(id)),
    addItem: (id: string, body: ItemBody) => api.post<ListItem>(`${list(id)}/items`, { ...body }),
    updateItem: (id: string, itemId: string, body: ItemBody) => api.put<ListItem>(item(id, itemId), { ...body }),
    removeItem: (id: string, itemId: string) => api.del<void>(item(id, itemId)),
    setDone: (id: string, itemId: string, done: boolean) => api.put<ListItem>(`${item(id, itemId)}/done`, { done }),
    reorder: (id: string, itemIds: string[]) => api.post<Partial<ListDetail> | null>(`${list(id)}/items/reorder`, { itemIds }),
    reserve: (id: string, itemId: string) => api.put<ListItem>(`${item(id, itemId)}/reserve`),
    release: (id: string, itemId: string) => api.del<ListItem>(`${item(id, itemId)}/reserve`),
    members: () => api.get<SpaceMember[]>(`/api/spaces/${encodeURIComponent(spaceId)}/members`),
  }
}
