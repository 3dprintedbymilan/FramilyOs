export const knownNotificationTypes = [
  'event.invited',
  'event.updated',
  'event.cancelled',
  'event.reminder',
  'memory.removal_requested',
  'feed.comment',
  'space.member_joined',
] as const

export type KnownNotificationType = (typeof knownNotificationTypes)[number]

export interface NotificationView {
  id: string
  type: string
  spaceId: string | null
  spaceName: string | null
  payload: Record<string, unknown>
  createdAt: string
  readAt: string | null
}

export interface NotificationPage {
  items: NotificationView[]
  nextCursor: string | null
}

export const maxBadgeCount = 99

export function formatBadge(count: number): string {
  if (!Number.isFinite(count) || count <= 0) return ''
  return count > maxBadgeCount ? `${maxBadgeCount}+` : String(Math.floor(count))
}

export interface NotificationText {
  key: string
  params: Record<string, string | number>
}

function text(value: unknown): string {
  return typeof value === 'string' ? value : ''
}

export function formatEventMoment(startsAt: unknown, timeZone: unknown, locale: string): string {
  const date = new Date(text(startsAt))
  if (Number.isNaN(date.getTime())) return ''
  const options: Intl.DateTimeFormatOptions = { dateStyle: 'medium', timeStyle: 'short' }
  const zone = text(timeZone)
  if (zone) {
    try {
      return new Intl.DateTimeFormat(locale, { ...options, timeZone: zone }).format(date)
    }
    catch {
      // unknown time zone: fall through to the viewer's zone
    }
  }
  return new Intl.DateTimeFormat(locale, options).format(date)
}

export function describeNotification(type: string, payload: Record<string, unknown> | null | undefined, locale: string): NotificationText {
  const data = payload ?? {}
  const spaceName = text(data.spaceName)
  const title = text(data.title)
  const when = formatEventMoment(data.startsAt, data.timeZone, locale)
  const eventParams = { title, when, spaceName }
  switch (type) {
    case 'event.invited':
      return { key: 'notifications.messages.eventInvited', params: eventParams }
    case 'event.updated':
      return { key: 'notifications.messages.eventUpdated', params: eventParams }
    case 'event.cancelled':
      return { key: 'notifications.messages.eventCancelled', params: eventParams }
    case 'event.reminder': {
      const hours = Number(data.hoursBefore)
      return Number.isFinite(hours) && hours > 0
        ? { key: 'notifications.messages.eventReminder', params: { ...eventParams, hours } }
        : { key: 'notifications.messages.eventReminderSoon', params: eventParams }
    }
    case 'memory.removal_requested':
      return { key: 'notifications.messages.memoryRemovalRequested', params: { requestedBy: text(data.requestedBy), spaceName } }
    case 'feed.comment':
      return { key: 'notifications.messages.feedComment', params: { commenterName: text(data.commenterName), excerpt: text(data.excerpt), spaceName } }
    case 'space.member_joined':
      return { key: 'notifications.messages.memberJoined', params: { memberName: text(data.memberName), spaceName } }
    default:
      return { key: 'notifications.messages.unknown', params: { spaceName } }
  }
}

export type NotificationIconKind = 'calendar' | 'calendarOff' | 'bell' | 'image' | 'comment' | 'userPlus' | 'generic'

export function notificationIcon(type: string): NotificationIconKind {
  switch (type) {
    case 'event.invited':
    case 'event.updated':
      return 'calendar'
    case 'event.cancelled':
      return 'calendarOff'
    case 'event.reminder':
      return 'bell'
    case 'memory.removal_requested':
      return 'image'
    case 'feed.comment':
      return 'comment'
    case 'space.member_joined':
      return 'userPlus'
    default:
      return 'generic'
  }
}

export const notificationIconPaths: Record<NotificationIconKind, string> = {
  calendar: 'M5 5h14v15H5zM5 9h14M9 3v4M15 3v4',
  calendarOff: 'M5 5h14v15H5zM5 9h14M9 3v4M15 3v4M9 13l6 5M15 13l-6 5',
  bell: 'M6 16V11a6 6 0 0112 0v5l1.5 2h-15zM10 21h4',
  image: 'M4 5h16v14H4zM4 15l5-5 4 4 3-3 4 4M9 9h.01',
  comment: 'M4 5h16v11H9l-5 4z',
  userPlus: 'M10 12a4 4 0 100-8 4 4 0 000 8zM3 21c0-4 3-6 7-6s7 2 7 6M19 8v6M16 11h6',
  generic: 'M12 3a6 6 0 00-6 6v4l-2 3h16l-2-3V9a6 6 0 00-6-6zM10 20h4',
}

/** Where a notification leads; null means it only gets marked as read. */
export function notificationTarget(item: Pick<NotificationView, 'type' | 'spaceId' | 'payload'>): string | null {
  const spaceId = item.spaceId
  if (!spaceId) return null
  const base = `/spaces/${encodeURIComponent(spaceId)}`
  switch (item.type) {
    case 'event.invited':
    case 'event.updated':
    case 'event.reminder': {
      const eventId = text(item.payload?.eventId)
      return eventId ? `${base}/events/${encodeURIComponent(eventId)}` : `${base}/events`
    }
    case 'event.cancelled':
      return `${base}/events`
    case 'memory.removal_requested':
      return `${base}/memories`
    case 'feed.comment':
      return `${base}/feed`
    case 'space.member_joined':
      return `${base}/members`
    default:
      return null
  }
}

export function markRead(items: readonly NotificationView[], id: string, readAt: string): NotificationView[] {
  return items.map((item) => (item.id === id && !item.readAt ? { ...item, readAt } : item))
}

export function markAllRead(items: readonly NotificationView[], readAt: string): NotificationView[] {
  return items.map((item) => (item.readAt ? item : { ...item, readAt }))
}
