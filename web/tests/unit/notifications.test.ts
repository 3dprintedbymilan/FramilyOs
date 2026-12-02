import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  describeNotification,
  formatBadge,
  knownNotificationTypes,
  markAllRead,
  markRead,
  notificationIcon,
  notificationIconPaths,
  notificationTarget,
} from '../../app/utils/notifications'
import type { NotificationView } from '../../app/utils/notifications'

const event = { eventId: 'e1', title: 'BBQ', startsAt: '2026-12-24T18:00:00Z', timeZone: 'Europe/Brussels', spaceName: 'Family' }

function lookup(messages: Record<string, unknown>, key: string): string {
  return key.split('.').slice(1).reduce<unknown>((node, part) => (node as Record<string, unknown>)[part], messages.notifications) as string
}

function render(template: string, params: Record<string, string | number>): string {
  return template.replace(/\{(\w+)\}/g, (_, name: string) => String(params[name]))
}

describe('formatBadge', () => {
  it('hides zero, negative and invalid counts', () => {
    expect(formatBadge(0)).toBe('')
    expect(formatBadge(-3)).toBe('')
    expect(formatBadge(Number.NaN)).toBe('')
  })

  it('shows exact counts up to 99 and caps above', () => {
    expect(formatBadge(1)).toBe('1')
    expect(formatBadge(99)).toBe('99')
    expect(formatBadge(100)).toBe('99+')
    expect(formatBadge(12345)).toBe('99+')
  })
})

describe('describeNotification', () => {
  it('describes event types with the date in the payload time zone', () => {
    const invited = describeNotification('event.invited', event, 'en')
    expect(invited.key).toBe('notifications.messages.eventInvited')
    expect(invited.params.title).toBe('BBQ')
    expect(String(invited.params.when)).toMatch(/Dec 24, 2026, 7:00\sPM/)
    expect(describeNotification('event.updated', event, 'en').key).toBe('notifications.messages.eventUpdated')
    expect(describeNotification('event.cancelled', event, 'en').key).toBe('notifications.messages.eventCancelled')
  })

  it('uses the time zone of the payload, not the viewer', () => {
    const newYork = describeNotification('event.invited', { ...event, timeZone: 'America/New_York' }, 'en')
    expect(String(newYork.params.when)).toMatch(/1:00\sPM/)
  })

  it('formats dates per locale', () => {
    expect(String(describeNotification('event.invited', event, 'nl').params.when)).toContain('19:00')
  })

  it('describes a created poll', () => {
    expect(describeNotification('poll.created', { pollId: 'p1', question: 'Pizza?', createdBy: 'Alex', spaceName: 'Family' }, 'en'))
      .toEqual({ key: 'notifications.messages.pollCreated', params: { createdBy: 'Alex', question: 'Pizza?', spaceName: 'Family' } })
    const params = describeNotification('poll.created', { pollId: 'p1', question: 'Pizza?', createdBy: 'Alex', spaceName: 'Family' }, 'nl').params
    expect(render(lookup(en as Record<string, unknown>, 'notifications.messages.pollCreated'), params)).toBe('Alex started a poll in Family: “Pizza?”')
    expect(render(lookup(nl as Record<string, unknown>, 'notifications.messages.pollCreated'), params)).toBe('Alex startte een poll in Family: “Pizza?”')
    expect(describeNotification('poll.created', null, 'en').params).toEqual({ createdBy: '', question: '', spaceName: '' })
  })

  it('describes birthday and date reminders with a relative day', () => {
    const turning = describeNotification('birthday.upcoming', { name: 'Alex', daysBefore: 1, turning: 30, spaceName: 'Family' }, 'en')
    expect(turning.key).toBe('notifications.messages.birthdayUpcomingTurning')
    expect(render(lookup(en as Record<string, unknown>, turning.key), turning.params)).toBe('Alex turns 30 tomorrow in Family.')
    const dutch = describeNotification('birthday.upcoming', { name: 'Alex', daysBefore: 1, turning: 30, spaceName: 'Family' }, 'nl')
    expect(render(lookup(nl as Record<string, unknown>, dutch.key), dutch.params)).toBe('Alex wordt morgen 30 in Family.')
    const plain = describeNotification('birthday.upcoming', { name: 'Alex', daysBefore: 7, spaceName: 'Family' }, 'en')
    expect(plain.key).toBe('notifications.messages.birthdayUpcoming')
    expect(render(lookup(en as Record<string, unknown>, plain.key), plain.params)).toBe('Alex has a birthday in 7 days in Family.')
    const date = describeNotification('date.upcoming', { title: 'Anniversary', daysBefore: 0, spaceName: 'Family' }, 'en')
    expect(render(lookup(en as Record<string, unknown>, date.key), date.params)).toBe('“Anniversary” is today in Family.')
    expect(describeNotification('date.upcoming', { title: 'X' }, 'en').params.when).toBe('today')
  })

  it('links calendar reminders to the members and the dates', () => {
    expect(notificationTarget({ spaceId: 's1', type: 'birthday.upcoming', payload: {} })).toBe('/spaces/s1/members')
    expect(notificationTarget({ spaceId: 's1', type: 'date.upcoming', payload: {} })).toBe('/spaces/s1/dates')
    expect(notificationIcon('birthday.upcoming')).toBe('cake')
    expect(notificationIcon('date.upcoming')).toBe('heart')
    expect(notificationIcon('couple.milestone_upcoming')).toBe('heart')
    expect(notificationTarget({ spaceId: 's1', type: 'couple.milestone_upcoming', payload: {} })).toBe('/spaces/s1/couple')
    expect(notificationTarget({ spaceId: 's1', type: 'couple.timeline_added', payload: {} })).toBe('/spaces/s1/couple/timeline')
    expect(notificationTarget({ spaceId: 's1', type: 'couple.ended', payload: {} })).toBe('/spaces/s1/couple')
    expect(describeNotification('couple.milestone_upcoming', { label: '100 days', daysBefore: 1, spaceName: 'Us' }, 'en').params).toMatchObject({ label: '100 days', when: 'tomorrow' })
  })

  it('falls back to the viewer zone for an invalid time zone', () => {
    const result = describeNotification('event.invited', { ...event, timeZone: 'Not/AZone' }, 'en')
    expect(String(result.params.when)).not.toBe('')
  })

  it('describes reminders with the hours before', () => {
    const reminder = describeNotification('event.reminder', { ...event, hoursBefore: 24 }, 'en')
    expect(reminder.key).toBe('notifications.messages.eventReminder')
    expect(reminder.params.hours).toBe(24)
    expect(describeNotification('event.reminder', event, 'en').key).toBe('notifications.messages.eventReminderSoon')
  })

  it('describes memory removal requests', () => {
    expect(describeNotification('memory.removal_requested', { mediaId: 'm', spaceName: 'Family', requestedBy: 'Sam' }, 'en'))
      .toEqual({ key: 'notifications.messages.memoryRemovalRequested', params: { requestedBy: 'Sam', spaceName: 'Family' } })
  })

  it('describes feed comments', () => {
    const result = describeNotification('feed.comment', { postId: 'p', commentId: 'c', spaceName: 'Family', commenterName: 'Alex', excerpt: 'Nice' }, 'nl')
    expect(result.key).toBe('notifications.messages.feedComment')
    expect(result.params).toMatchObject({ commenterName: 'Alex', excerpt: 'Nice' })
  })

  it('describes members joining', () => {
    expect(describeNotification('space.member_joined', { spaceName: 'Family', memberName: 'Robin' }, 'en'))
      .toEqual({ key: 'notifications.messages.memberJoined', params: { memberName: 'Robin', spaceName: 'Family' } })
  })

  it('describes added expenses with the amount in the viewer locale', () => {
    const payload = { expenseId: 'x1', description: 'Dinner', amountMinor: 123456, currency: 'EUR', spaceName: 'Family', addedBy: 'Alex' }
    const en = describeNotification('expense.added', payload, 'en')
    expect(en.key).toBe('notifications.messages.expenseAdded')
    expect(en.params).toEqual({ addedBy: 'Alex', description: 'Dinner', spaceName: 'Family', amount: '€1,234.56' })
    expect(String(describeNotification('expense.added', payload, 'nl').params.amount).replace(/\s/g, ' ')).toBe('€ 1.234,56')
    expect(String(describeNotification('expense.added', { ...payload, currency: 'JPY', amountMinor: 1500 }, 'en').params.amount)).toContain('1,500')
  })

  it('describes recorded payments', () => {
    const payload = { settlementId: 's1', amountMinor: 1050, currency: 'EUR', spaceName: 'Family', fromName: 'Sam', toName: 'Alex' }
    const result = describeNotification('settlement.recorded', payload, 'en')
    expect(result.key).toBe('notifications.messages.settlementRecorded')
    expect(result.params).toEqual({ fromName: 'Sam', toName: 'Alex', spaceName: 'Family', amount: '€10.50' })
  })

  it('drops the amount when the payload has none', () => {
    expect(describeNotification('expense.added', { description: 'Dinner', addedBy: 'Alex' }, 'en').key).toBe('notifications.messages.expenseAddedNoAmount')
    expect(describeNotification('expense.added', { amountMinor: '12', currency: 'EUR' }, 'en').key).toBe('notifications.messages.expenseAddedNoAmount')
    expect(describeNotification('settlement.recorded', { amountMinor: 5 }, 'en').key).toBe('notifications.messages.settlementRecordedNoAmount')
  })

  it('falls back for unknown types and missing payloads', () => {
    expect(describeNotification('quiz.started', { x: 1 }, 'en').key).toBe('notifications.messages.unknown')
    expect(describeNotification('quiz.started', null, 'en').key).toBe('notifications.messages.unknown')
    expect(describeNotification('event.invited', undefined, 'en').params.when).toBe('')
  })

  it('has a sentence in both languages for every type', () => {
    const payloads: Record<string, Record<string, unknown>> = {
      'event.invited': event,
      'event.updated': event,
      'event.cancelled': event,
      'event.reminder': { ...event, hoursBefore: 1 },
      'memory.removal_requested': { requestedBy: 'Sam' },
      'feed.comment': { commenterName: 'Alex', excerpt: 'Hi' },
      'space.member_joined': { memberName: 'Robin' },
      'expense.added': { addedBy: 'Alex', description: 'Dinner', amountMinor: 1000, currency: 'EUR' },
      'settlement.recorded': { fromName: 'Sam', toName: 'Alex', amountMinor: 1000, currency: 'EUR' },
      'poll.created': { pollId: 'p1', question: 'Pizza?', createdBy: 'Alex' },
      'birthday.upcoming': { name: 'Alex', daysBefore: 1, turning: 30, spaceName: 'Family' },
      'birthday.upcoming.partial': { name: 'Alex', daysBefore: 7, spaceName: 'Family' },
      'date.upcoming': { title: 'Anniversary', daysBefore: 0, spaceName: 'Family' },
      'couple.info_updated': { spaceName: 'Us' },
      'couple.milestone_upcoming': { label: '100 days', daysBefore: 1, date: '2026-07-16', spaceName: 'Us' },
      'couple.ended': { spaceName: 'Us' },
      'couple.timeline_added': { title: 'Beach day', spaceName: 'Us' },
      'couple.timeline_added.partial': { spaceName: 'Us' },
      'calendar.reauth_needed': { provider: 'google' },
      'calendar.reauth_needed.microsoft': { provider: 'microsoft' },
      'calendar.reauth_needed.partial': {},
      'poll.created.partial': {},
      'expense.added.partial': {},
      'something.else': {},
    }
    for (const [type, payload] of Object.entries(payloads)) {
      const described = describeNotification(type, payload, 'en')
      for (const messages of [en, nl]) {
        const template = lookup(messages as Record<string, unknown>, described.key)
        expect(template, `${type} ${described.key}`).toBeTruthy()
        const text = render(template, described.params)
        expect(text).not.toContain('undefined')
        expect(text).not.toMatch(/\{\w+\}/)
      }
    }
  })
})

describe('notification icons and targets', () => {
  it('maps every known type to a drawn icon', () => {
    for (const type of knownNotificationTypes) {
      expect(notificationIconPaths[notificationIcon(type)]).toBeTruthy()
    }
    expect(notificationIcon('nope')).toBe('generic')
  })

  it('routes notifications to their pages', () => {
    const base = { spaceId: 's1' }
    expect(notificationTarget({ ...base, type: 'event.invited', payload: { eventId: 'e1' } })).toBe('/spaces/s1/events/e1')
    expect(notificationTarget({ ...base, type: 'event.updated', payload: { eventId: 'e1' } })).toBe('/spaces/s1/events/e1')
    expect(notificationTarget({ ...base, type: 'event.reminder', payload: { eventId: 'e1' } })).toBe('/spaces/s1/events/e1')
    expect(notificationTarget({ ...base, type: 'event.cancelled', payload: { eventId: 'e1' } })).toBe('/spaces/s1/events')
    expect(notificationTarget({ ...base, type: 'memory.removal_requested', payload: {} })).toBe('/spaces/s1/memories')
    expect(notificationTarget({ ...base, type: 'feed.comment', payload: {} })).toBe('/spaces/s1/feed')
    expect(notificationTarget({ ...base, type: 'space.member_joined', payload: {} })).toBe('/spaces/s1/members')
    expect(notificationTarget({ ...base, type: 'expense.added', payload: { expenseId: 'x' } })).toBe('/spaces/s1/expenses')
    expect(notificationTarget({ ...base, type: 'settlement.recorded', payload: {} })).toBe('/spaces/s1/expenses')
    expect(notificationTarget({ ...base, type: 'poll.created', payload: { pollId: 'p 1' } })).toBe('/spaces/s1/polls/p%201')
    expect(notificationTarget({ ...base, type: 'poll.created', payload: {} })).toBe('/spaces/s1/polls')
    expect(notificationIcon('poll.created')).toBe('poll')
    expect(notificationTarget({ spaceId: null, type: 'calendar.reauth_needed', payload: {} })).toBe('/profile')
    expect(notificationIcon('calendar.reauth_needed')).toBe('calendarOff')
  })

  it('has no target for unknown types or removed spaces', () => {
    expect(notificationTarget({ spaceId: 's1', type: 'quiz.started', payload: {} })).toBeNull()
    expect(notificationTarget({ spaceId: null, type: 'feed.comment', payload: {} })).toBeNull()
  })
})

describe('read state helpers', () => {
  const make = (id: string, readAt: string | null): NotificationView => ({ id, type: 'x', spaceId: null, spaceName: null, payload: {}, createdAt: '2026-01-01T00:00:00Z', readAt })

  it('marks one item read without touching others or already read items', () => {
    const list = [make('a', null), make('b', null), make('c', '2026-01-02T00:00:00Z')]
    const next = markRead(list, 'a', '2026-02-01T00:00:00Z')
    expect(next.map((item) => item.readAt)).toEqual(['2026-02-01T00:00:00Z', null, '2026-01-02T00:00:00Z'])
    expect(markRead(list, 'c', '2026-02-01T00:00:00Z')[2]!.readAt).toBe('2026-01-02T00:00:00Z')
    expect(list[0]!.readAt).toBeNull()
  })

  it('marks all items read once', () => {
    const next = markAllRead([make('a', null), make('c', '2026-01-02T00:00:00Z')], '2026-02-01T00:00:00Z')
    expect(next.map((item) => item.readAt)).toEqual(['2026-02-01T00:00:00Z', '2026-01-02T00:00:00Z'])
  })
})
