import type { NotificationPreferences } from '~/utils/notificationPrefs'
import { normalizePreferences, toPreferencesBody } from '~/utils/notificationPrefs'
import type { PushDevice } from '~/utils/push'
import { normalizeDevices } from '~/utils/push'

export function useNotificationPrefsApi() {
  const api = useApi()
  const path = '/api/me/notification-preferences'

  return {
    get: async (): Promise<NotificationPreferences> => normalizePreferences(await api.get<NotificationPreferences>(path)),
    save: async (prefs: NotificationPreferences): Promise<NotificationPreferences> =>
      normalizePreferences(await api.put<NotificationPreferences>(path, toPreferencesBody(prefs))),
  }
}

export function usePushApi() {
  const api = useApi()
  const base = '/api/me/push-subscriptions'
  const one = (id: string) => `${base}/${encodeURIComponent(id)}`

  return {
    publicKey: async (): Promise<string> => (await api.get<{ publicKey: string }>('/api/push/public-key')).publicKey,
    list: async (): Promise<PushDevice[]> => normalizeDevices(await api.get<PushDevice[] | { items: PushDevice[] }>(base)),
    register: (subscription: { endpoint: string, keys: { p256dh: string, auth: string } }, label: string) =>
      api.post<Partial<PushDevice>>(base, { endpoint: subscription.endpoint, keys: subscription.keys, label }),
    remove: (id: string) => api.del<void>(one(id)),
    test: (id: string) => api.post<void>(`${one(id)}/test`),
  }
}
