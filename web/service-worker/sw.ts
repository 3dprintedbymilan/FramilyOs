/// <reference lib="webworker" />
import { clientsClaim } from 'workbox-core'
import { cleanupOutdatedCaches, createHandlerBoundToURL, precacheAndRoute } from 'workbox-precaching'
import { NavigationRoute, registerRoute } from 'workbox-routing'
import { parsePushPayload, sameOriginPath } from '../app/utils/pushPayload'

declare const self: ServiceWorkerGlobalScope & { __WB_MANIFEST: (string | { url: string, revision: string | null })[] }

self.skipWaiting()
clientsClaim()
cleanupOutdatedCaches()
precacheAndRoute(self.__WB_MANIFEST, { cleanURLs: true })
registerRoute(new NavigationRoute(createHandlerBoundToURL('/')))

self.addEventListener('push', (event) => {
  let raw: unknown = null
  try {
    raw = event.data?.json()
  }
  catch {
    raw = { body: event.data?.text() }
  }
  const payload = parsePushPayload(raw, self.location.origin)
  event.waitUntil(self.registration.showNotification(payload.title, {
    body: payload.body,
    icon: '/icon-192.png',
    badge: '/icon-192.png',
    tag: payload.tag,
    data: { url: payload.url, type: payload.type },
  }))
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const data = event.notification.data as { url?: string } | undefined
  const path = sameOriginPath(data?.url, self.location.origin)
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    const open = windows.find((client) => new URL(client.url).origin === self.location.origin)
    if (open) {
      await open.focus()
      const current = new URL(open.url)
      if (`${current.pathname}${current.search}` !== path) await open.navigate(path)
      return
    }
    await self.clients.openWindow(path)
  })())
})
