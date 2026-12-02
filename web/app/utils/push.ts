export type PushState = 'loading' | 'unsupported' | 'unavailable' | 'default' | 'denied' | 'enabled'

export interface PushDevice {
  id: string
  label: string
  createdAt: string
  lastSuccessAt: string | null
}

export interface PushEnvironment {
  hasServiceWorker: boolean
  hasPushManager: boolean
  hasNotification: boolean
}

export function pushSupported(env: PushEnvironment): boolean {
  return env.hasServiceWorker && env.hasPushManager && env.hasNotification
}

export function derivePushState(input: { supported: boolean, available: boolean, permission: NotificationPermission, subscribed: boolean }): Exclude<PushState, 'loading'> {
  if (!input.supported) return 'unsupported'
  if (!input.available) return 'unavailable'
  if (input.permission === 'denied') return 'denied'
  if (input.permission === 'granted' && input.subscribed) return 'enabled'
  return 'default'
}

export function urlBase64ToUint8Array(value: string): Uint8Array<ArrayBuffer> {
  const padded = value + '='.repeat((4 - (value.length % 4)) % 4)
  const raw = atob(padded.replace(/-/g, '+').replace(/_/g, '/'))
  const bytes = new Uint8Array(new ArrayBuffer(raw.length))
  for (let index = 0; index < raw.length; index += 1) bytes[index] = raw.charCodeAt(index)
  return bytes
}

export function deviceLabel(userAgent: string): string {
  const browser = /edg\//i.test(userAgent) ? 'Edge'
    : /firefox|fxios/i.test(userAgent) ? 'Firefox'
      : /opr\/|opera/i.test(userAgent) ? 'Opera'
        : /chrome|crios/i.test(userAgent) ? 'Chrome'
          : /safari/i.test(userAgent) ? 'Safari'
            : 'Browser'
  const system = /iphone|ipad/i.test(userAgent) ? 'iOS'
    : /android/i.test(userAgent) ? 'Android'
      : /windows/i.test(userAgent) ? 'Windows'
        : /mac os/i.test(userAgent) ? 'macOS'
          : /linux/i.test(userAgent) ? 'Linux'
            : ''
  return system ? `${browser} on ${system}` : browser
}

export function normalizeDevices(raw: PushDevice[] | { items?: PushDevice[] } | null | undefined): PushDevice[] {
  const list = Array.isArray(raw) ? raw : raw?.items ?? []
  return list.map((device) => ({ ...device, label: device.label || '', lastSuccessAt: device.lastSuccessAt ?? null }))
}
