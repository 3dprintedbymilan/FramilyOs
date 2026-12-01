import type { Page } from '~/utils/feed'
import type { Quote, QuoteBody, QuoteFilters } from '~/utils/quotes'
import type { SpaceMember } from '~/utils/spaces'

export function useQuotesApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}`
  const quote = (id: string) => `${base}/quotes/${encodeURIComponent(id)}`

  return {
    list: (filters: QuoteFilters, cursor?: string | null, limit?: number) =>
      api.get<Page<Quote>>(`${base}/quotes${quotesQuery(filters, cursor, limit)}`),
    random: async (): Promise<Quote | null> => (await api.get<Quote | undefined>(`${base}/quotes/random`)) ?? null,
    create: (body: QuoteBody) => api.post<Quote>(`${base}/quotes`, { ...body }),
    update: (id: string, body: QuoteBody) => api.put<Quote>(quote(id), { ...body }),
    remove: (id: string) => api.del<void>(quote(id)),
    favorite: (id: string) => api.put<void>(`${quote(id)}/favorite`),
    unfavorite: (id: string) => api.del<void>(`${quote(id)}/favorite`),
    members: () => api.get<SpaceMember[]>(`${base}/members`),
  }
}
