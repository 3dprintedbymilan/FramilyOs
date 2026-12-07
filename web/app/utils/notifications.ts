import { formatMoney } from './money'

export const knownNotificationTypes = [
  'event.invited',
  'event.updated',
  'event.cancelled',
  'event.reminder',
  'memory.removal_requested',
  'feed.comment',
  'space.member_joined',
  'expense.added',
  'settlement.recorded',
  'poll.created',
  'birthday.upcoming',
  'date.upcoming',
  'calendar.reauth_needed',
  'couple.info_updated',
  'couple.milestone_upcoming',
  'couple.ended',
  'couple.timeline_added',
  'trip.invited',
  'trip.updated',
  'trip.reminder',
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

function moneyText(minor: unknown, currency: unknown, locale: string): string {
  const code = text(currency)
  if (typeof minor !== 'number' || !Number.isSafeInteger(minor) || !code) return ''
  return formatMoney(minor, code, locale)
}

function relativeDay(daysBefore: unknown, locale: string): string {
  const days = Number(daysBefore)
  const safe = Number.isFinite(days) && days >= 0 ? Math.floor(days) : 0
  return new Intl.RelativeTimeFormat(locale, { numeric: 'auto' }).format(safe, 'day')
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
    case 'expense.added': {
      const amount = moneyText(data.amountMinor, data.currency, locale)
      const params = { addedBy: text(data.addedBy), description: text(data.description), spaceName }
      return amount
        ? { key: 'notifications.messages.expenseAdded', params: { ...params, amount } }
        : { key: 'notifications.messages.expenseAddedNoAmount', params }
    }
    case 'settlement.recorded': {
      const amount = moneyText(data.amountMinor, data.currency, locale)
      const params = { fromName: text(data.fromName), toName: text(data.toName), spaceName }
      return amount
        ? { key: 'notifications.messages.settlementRecorded', params: { ...params, amount } }
        : { key: 'notifications.messages.settlementRecordedNoAmount', params }
    }
    case 'poll.created':
      return { key: 'notifications.messages.pollCreated', params: { createdBy: text(data.createdBy), question: text(data.question), spaceName } }
    case 'birthday.upcoming': {
      const params = { name: text(data.name) || text(data.title), when: relativeDay(data.daysBefore, locale), spaceName }
      const turning = Number(data.turning)
      return Number.isFinite(turning) && turning > 0
        ? { key: 'notifications.messages.birthdayUpcomingTurning', params: { ...params, turning } }
        : { key: 'notifications.messages.birthdayUpcoming', params }
    }
    case 'date.upcoming':
      return { key: 'notifications.messages.dateUpcoming', params: { title: text(data.title) || text(data.name), when: relativeDay(data.daysBefore, locale), spaceName } }
    case 'calendar.reauth_needed': {
      const provider = text(data.provider).toLowerCase()
      if (provider === 'google') return { key: 'notifications.messages.calendarReauthGoogle', params: {} }
      if (provider === 'microsoft') return { key: 'notifications.messages.calendarReauthMicrosoft', params: {} }
      return { key: 'notifications.messages.calendarReauthNeeded', params: {} }
    }
    case 'couple.info_updated':
      return { key: 'notifications.messages.coupleInfoUpdated', params: { spaceName } }
    case 'couple.milestone_upcoming':
      return { key: 'notifications.messages.coupleMilestoneUpcoming', params: { label: text(data.label) || text(data.title), when: relativeDay(data.daysBefore, locale), spaceName } }
    case 'couple.ended':
      return { key: 'notifications.messages.coupleEnded', params: { spaceName } }
    case 'couple.timeline_added':
      return title
        ? { key: 'notifications.messages.coupleTimelineAdded', params: { title, spaceName } }
        : { key: 'notifications.messages.coupleTimelineAddedNoTitle', params: { spaceName } }
    case 'trip.invited':
      return { key: 'notifications.messages.tripInvited', params: { name: tripName(data), invitedBy: text(data.invitedBy) || text(data.addedBy), spaceName } }
    case 'trip.updated':
      return { key: 'notifications.messages.tripUpdated', params: { name: tripName(data), spaceName } }
    case 'trip.reminder': {
      const days = Number(data.daysBefore)
      return Number.isFinite(days) && days > 0
        ? { key: 'notifications.messages.tripReminder', params: { name: tripName(data), when: relativeDay(days, locale), spaceName } }
        : { key: 'notifications.messages.tripReminderSoon', params: { name: tripName(data), spaceName } }
    }
    default:
      return { key: 'notifications.messages.unknown', params: { spaceName } }
  }
}

function tripName(data: Record<string, unknown>): string {
  return text(data.tripName) || text(data.name) || text(data.title)
}

export type NotificationIconKind = 'plane' | 'cake' | 'heart' | 'calendar' | 'calendarOff' | 'bell' | 'image' | 'comment' | 'userPlus' | 'coin' | 'poll' | 'generic'

export function notificationIcon(type: string): NotificationIconKind {
  switch (type) {
    case 'event.invited':
    case 'event.updated':
      return 'calendar'
    case 'event.cancelled':
    case 'calendar.reauth_needed':
      return 'calendarOff'
    case 'event.reminder':
      return 'bell'
    case 'memory.removal_requested':
      return 'image'
    case 'feed.comment':
      return 'comment'
    case 'space.member_joined':
      return 'userPlus'
    case 'expense.added':
    case 'settlement.recorded':
      return 'coin'
    case 'poll.created':
      return 'poll'
    case 'trip.invited':
    case 'trip.updated':
    case 'trip.reminder':
      return 'plane'
    case 'birthday.upcoming':
      return 'cake'
    case 'date.upcoming':
    case 'couple.info_updated':
    case 'couple.milestone_upcoming':
    case 'couple.timeline_added':
    case 'couple.ended':
      return 'heart'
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
  coin: 'M12 3v18M16 7c-1-1.5-3-2-4-2-2 0-4 1-4 3s2 2.5 4 3 4 1 4 3-2 3-4 3c-1.5 0-3-.5-4-2',
  poll: 'M5 20V10M12 20V4M19 20v-7',
  plane: 'M3 12l18-8-6 17-3-7z',
  cake: 'M4 20h16M5 20v-6h14v6M5 14c2 0 2-2 3.5-2s1.5 2 3.5 2 2-2 3.5-2 1.5 2 3.5 2M12 11V8M12 6.5V6',
  heart: 'M12 20s-7-4.4-7-10a4 4 0 017-2.5A4 4 0 0119 10c0 5.6-7 10-7 10z',
  generic: 'M12 3a6 6 0 00-6 6v4l-2 3h16l-2-3V9a6 6 0 00-6-6zM10 20h4',
}

/** Where a notification leads; null means it only gets marked as read. */
export function notificationTarget(item: Pick<NotificationView, 'type' | 'spaceId' | 'payload'>): string | null {
  if (item.type === 'calendar.reauth_needed') return '/profile'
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
    case 'expense.added':
    case 'settlement.recorded':
      return `${base}/expenses`
    case 'poll.created': {
      const pollId = text(item.payload?.pollId)
      return pollId ? `${base}/polls/${encodeURIComponent(pollId)}` : `${base}/polls`
    }
    case 'trip.invited':
    case 'trip.updated':
    case 'trip.reminder': {
      const tripId = text(item.payload?.tripId)
      return tripId ? `${base}/trips/${encodeURIComponent(tripId)}` : `${base}/trips`
    }
    case 'birthday.upcoming':
      return `${base}/members`
    case 'date.upcoming':
      return `${base}/dates`
    case 'couple.info_updated':
    case 'couple.milestone_upcoming':
    case 'couple.ended':
      return `${base}/couple`
    case 'couple.timeline_added':
      return `${base}/couple/timeline`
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
