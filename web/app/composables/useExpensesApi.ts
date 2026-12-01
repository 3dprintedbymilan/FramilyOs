import type { Page } from '~/utils/feed'
import type { BalancesResponse, Expense, ExpenseBody, Settlement, SettlementBody } from '~/utils/expenses'
import type { SpaceMember } from '~/utils/spaces'

function query(cursor?: string | null, limit?: number): string {
  const search = new URLSearchParams()
  if (cursor) search.set('cursor', cursor)
  if (limit) search.set('limit', String(limit))
  const text = search.toString()
  return text ? `?${text}` : ''
}

export function useExpensesApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}`
  const expense = (id: string) => `${base}/expenses/${encodeURIComponent(id)}`

  return {
    list: (cursor?: string | null, limit?: number) => api.get<Page<Expense>>(`${base}/expenses${query(cursor, limit)}`),
    get: (id: string) => api.get<Expense>(expense(id)),
    create: (body: ExpenseBody) => api.post<Expense>(`${base}/expenses`, { ...body }),
    update: (id: string, body: ExpenseBody) => api.put<Expense>(expense(id), { ...body }),
    remove: (id: string) => api.del<void>(expense(id)),
    settlements: (cursor?: string | null, limit?: number) => api.get<Page<Settlement>>(`${base}/settlements${query(cursor, limit)}`),
    recordSettlement: (body: SettlementBody) => api.post<Settlement>(`${base}/settlements`, { ...body }),
    removeSettlement: (id: string) => api.del<void>(`${base}/settlements/${encodeURIComponent(id)}`),
    balances: () => api.get<BalancesResponse>(`${base}/balances`),
    members: () => api.get<SpaceMember[]>(`${base}/members`),
  }
}
