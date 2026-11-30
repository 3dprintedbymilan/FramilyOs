import type { NotificationPage } from '~/utils/notifications'

export const unreadPollIntervalMs = 60_000

export function useNotificationsApi() {
  const api = useApi()
  return {
    list: (cursor: string | null, limit?: number) => {
      const params = new URLSearchParams()
      if (cursor) params.set('cursor', cursor)
      if (limit) params.set('limit', String(limit))
      const query = params.toString()
      return api.get<NotificationPage>(`/api/notifications${query ? `?${query}` : ''}`)
    },
    unreadCount: () => api.get<{ count: number }>('/api/notifications/unread-count'),
    markRead: (id: string) => api.post<void>(`/api/notifications/${encodeURIComponent(id)}/read`),
    markAllRead: () => api.post<void>('/api/notifications/read-all'),
    dismiss: (id: string) => api.del<void>(`/api/notifications/${encodeURIComponent(id)}`),
  }
}

let timer: ReturnType<typeof setInterval> | null = null
let detach: (() => void) | null = null
let version = 0

export function useNotifications() {
  const notificationsApi = useNotificationsApi()
  const count = useState<number>('notifications-unread', () => 0)

  async function refreshCount() {
    const started = version
    try {
      const result = await notificationsApi.unreadCount()
      if (started === version && Number.isFinite(result.count)) count.value = Math.max(0, result.count)
    }
    catch {
      // keep the last known count; the next poll tries again
    }
  }

  function adjustCount(delta: number) {
    version += 1
    count.value = Math.max(0, count.value + delta)
  }

  function setCount(value: number) {
    version += 1
    count.value = Math.max(0, value)
  }

  function tick() {
    if (document.visibilityState === 'visible') void refreshCount()
  }

  function startPolling() {
    if (import.meta.server || timer) return
    void refreshCount()
    timer = setInterval(tick, unreadPollIntervalMs)
    window.addEventListener('focus', tick)
    document.addEventListener('visibilitychange', tick)
    detach = () => {
      window.removeEventListener('focus', tick)
      document.removeEventListener('visibilitychange', tick)
    }
  }

  function stopPolling() {
    if (timer) clearInterval(timer)
    timer = null
    detach?.()
    detach = null
    setCount(0)
  }

  return { count, refreshCount, adjustCount, setCount, startPolling, stopPolling }
}
