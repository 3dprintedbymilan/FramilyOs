import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie } from './mockFeed'
import { makeSpace, member } from './mockSpaces'
import type { MockSpace } from './mockSpaces'

/*
 * Stateful fake of the Couple API (see the Couple contract). Private notes are filtered the way the real API does it:
 * a `Mine` note of the partner is never part of any response, count or overview.
 */

export const coupleNow = Date.parse('2026-07-15T10:00:00Z')
export const coupleToday = '2026-07-15'

export interface StoredEntry {
  id: string
  title: string
  body: string | null
  date: string
  kind: string
  mediaItemIds: string[]
  createdBy: string
  createdAt: string
}

export interface StoredNote {
  id: string
  owner: string
  title: string | null
  body: string
  visibility: 'Mine' | 'Shared'
  createdAt: string
}

export interface StoredIdea {
  id: string
  title: string
  notes: string | null
  location: string | null
  estimatedCostCents: number | null
  status: 'Idea' | 'Planned' | 'Done'
  plannedFor: string | null
  eventId: string | null
  createdBy: string
  createdAt: string
  rating: number | null
}

export interface CoupleCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface CoupleMock {
  space: MockSpace
  spaceId: string
  startDate: string | null
  nickname: string | null
  entries: StoredEntry[]
  notes: StoredNote[]
  ideas: StoredIdea[]
  media: { id: string, caption: string | null }[]
  upcoming: Record<string, unknown>[]
  calls: CoupleCall[]
  failNextOverview: number
  failNextTimeline: number
  failNextNotes: number
  failNextIdeas: number
  forceError: { match: RegExp, status: number, code?: string, errors?: Record<string, string[]> } | null
}

let counter = 0

export function makeCoupleSpace(id = 's1', name = 'Us two'): MockSpace {
  const space = makeSpace(id, name, 'Owner', ['feed', 'events', 'memories', 'calendar', 'couple'])
  space.type = 'Couple'
  space.description = null
  space.members = [member(profile.id, profile.displayName, 'Owner'), member(alex.userId, 'Alex', 'Member')]
  return space
}

export function newCoupleMock(space: MockSpace = makeCoupleSpace()): CoupleMock {
  return {
    space,
    spaceId: space.id,
    startDate: null,
    nickname: null,
    entries: [],
    notes: [],
    ideas: [],
    media: [],
    upcoming: [],
    calls: [],
    failNextOverview: 0,
    failNextTimeline: 0,
    failNextNotes: 0,
    failNextIdeas: 0,
    forceError: null,
  }
}

export function seedEntry(mock: CoupleMock, input: Partial<StoredEntry> = {}): StoredEntry {
  counter += 1
  const entry: StoredEntry = {
    id: input.id ?? `e${counter}`,
    title: input.title ?? `Moment ${counter}`,
    body: input.body ?? null,
    date: input.date ?? '2026-05-01',
    kind: input.kind ?? 'Moment',
    mediaItemIds: input.mediaItemIds ?? [],
    createdBy: input.createdBy ?? alex.userId,
    createdAt: input.createdAt ?? `${input.date ?? '2026-05-01'}T12:00:00Z`,
  }
  mock.entries.push(entry)
  return entry
}

export function seedNote(mock: CoupleMock, input: Partial<StoredNote> = {}): StoredNote {
  counter += 1
  const note: StoredNote = {
    id: input.id ?? `n${counter}`,
    owner: input.owner ?? profile.id,
    title: input.title ?? null,
    body: input.body ?? `Note ${counter}`,
    visibility: input.visibility ?? 'Mine',
    createdAt: input.createdAt ?? new Date(coupleNow - counter * 1000).toISOString(),
  }
  mock.notes.push(note)
  return note
}

export function seedIdea(mock: CoupleMock, input: Partial<StoredIdea> = {}): StoredIdea {
  counter += 1
  const idea: StoredIdea = {
    id: input.id ?? `d${counter}`,
    title: input.title ?? `Idea ${counter}`,
    notes: input.notes ?? null,
    location: input.location ?? null,
    estimatedCostCents: input.estimatedCostCents ?? null,
    status: input.status ?? 'Idea',
    plannedFor: input.plannedFor ?? null,
    eventId: input.eventId ?? null,
    createdBy: input.createdBy ?? profile.id,
    createdAt: input.createdAt ?? new Date(coupleNow - counter * 1000).toISOString(),
    rating: input.rating ?? null,
  }
  mock.ideas.push(idea)
  return idea
}

// ------------------------------------------------------------ views

const author = (userId: string) => (userId === profile.id ? jamie : alex)
const dayMs = 86_400_000
const keyMs = (key: string) => Date.parse(`${key}T00:00:00Z`)
const addDays = (key: string, days: number) => new Date(keyMs(key) + days * dayMs).toISOString().slice(0, 10)
const diffDays = (from: string, to: string) => Math.round((keyMs(to) - keyMs(from)) / dayMs)

export function infoView(mock: CoupleMock) {
  const start = mock.startDate
  const milestones = start
    ? [100, 200, 365, 500, 1000, 2000].map((days) => {
        const date = addDays(start, days)
        const until = diffDays(coupleToday, date)
        return { key: `days-${days}`, label: `${days} days`, date, daysFromStart: days, reached: until <= 0, daysUntil: until > 0 ? until : null }
      })
    : []
  let nextAnniversary = null
  if (start) {
    const years = Number(coupleToday.slice(0, 4)) - Number(start.slice(0, 4))
    let candidate = `${coupleToday.slice(0, 4)}${start.slice(4)}`
    let n = years
    if (candidate < coupleToday) {
      candidate = `${Number(coupleToday.slice(0, 4)) + 1}${start.slice(4)}`
      n += 1
    }
    nextAnniversary = { date: candidate, years: n, daysUntil: diffDays(coupleToday, candidate) }
  }
  return {
    startDate: start,
    nickname: mock.nickname,
    milestones,
    nextAnniversary,
    daysTogether: start ? diffDays(start, coupleToday) : null,
    partner: alex,
  }
}

export function entryView(entry: StoredEntry) {
  return {
    id: entry.id,
    spaceId: 's1',
    title: entry.title,
    body: entry.body,
    date: entry.date,
    kind: entry.kind,
    mediaItemIds: entry.mediaItemIds,
    createdBy: author(entry.createdBy),
    createdAt: entry.createdAt,
    updatedAt: null,
    canManage: true,
  }
}

const visibleNotes = (mock: CoupleMock) => mock.notes.filter((note) => note.owner === profile.id || note.visibility === 'Shared')

export function noteView(note: StoredNote) {
  return { id: note.id, title: note.title, body: note.body, visibility: note.visibility, createdAt: note.createdAt, updatedAt: null, isMine: note.owner === profile.id }
}

export function ideaView(idea: StoredIdea) {
  return { ...idea, createdBy: author(idea.createdBy) }
}

// ------------------------------------------------------------ validation

type Body = Record<string, any>

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

const realDate = (value: unknown) => /^\d{4}-\d{2}-\d{2}$/.test(String(value)) && !Number.isNaN(Date.parse(`${value}T00:00:00Z`))

function validateEntry(body: Body) {
  const errors: Record<string, string[]> = {}
  const title = String(body.title ?? '').trim()
  if (!title || title.length > 100) errors.title = ['The title must be 1 to 100 characters.']
  if (body.body && String(body.body).length > 2000) errors.body = ['The text is too long.']
  if (!realDate(body.date)) errors.date = ['Enter a valid date.']
  if (Array.isArray(body.mediaItemIds) && body.mediaItemIds.length > 10) errors.mediaItemIds = ['At most 10 photos.']
  return Object.keys(errors).length ? errors : null
}

function validateNote(body: Body) {
  const errors: Record<string, string[]> = {}
  const text = String(body.body ?? '').trim()
  if (!text || text.length > 5000) errors.body = ['The note must be 1 to 5000 characters.']
  if (body.title && String(body.title).length > 80) errors.title = ['The title is too long.']
  return Object.keys(errors).length ? errors : null
}

function validateIdea(body: Body) {
  const errors: Record<string, string[]> = {}
  const title = String(body.title ?? '').trim()
  if (!title || title.length > 100) errors.title = ['The title must be 1 to 100 characters.']
  return Object.keys(errors).length ? errors : null
}

// ------------------------------------------------------------ api

export async function mockCoupleApi(page: Page, mock: CoupleMock): Promise<CoupleMock> {
  await page.route(/\/api\/spaces\/[^/]+\/memories\/media(\/|\?|$)/, (route) => {
    const pixel = 'data:image/gif;base64,R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw=='
    const items = mock.media.map((item) => ({
      id: item.id, spaceId: mock.spaceId, albumId: null, kind: 'Image', contentType: 'image/png', sizeBytes: 100, url: pixel, thumbnailUrl: pixel,
      width: 1, height: 1, durationSeconds: null, caption: item.caption, takenAt: '2026-05-15T10:00:00Z', uploadedBy: alex, createdAt: '2026-05-15T10:00:00Z', canManage: false,
    }))
    return route.fulfill({ json: { items, nextCursor: null } })
  })

  await page.route(/\/api\/spaces\/[^/]+\/couple(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , area, id, action] = parts
    const body: Body | undefined = request.postData() ? request.postDataJSON() : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) {
      return problem(route, mock.forceError.status, mock.forceError.code, mock.forceError.errors)
    }
    const archived = mock.space.status === 'Archived'
    const write = method !== 'GET'
    if (write && archived && area !== 'end') return problem(route, 409, 'space_archived')

    if (!area) {
      if (method === 'GET') return route.fulfill({ json: infoView(mock) })
      if (body!.startDate && !realDate(body!.startDate)) return problem(route, 400, 'validation_failed', { startDate: ['Enter a valid date.'] })
      if (body!.nickname && String(body!.nickname).length > 40) return problem(route, 400, 'validation_failed', { nickname: ['The nickname is too long.'] })
      mock.startDate = body!.startDate ?? null
      mock.nickname = body!.nickname ?? null
      return route.fulfill({ json: infoView(mock) })
    }

    if (area === 'end') {
      mock.space.status = 'Archived'
      return route.fulfill({ status: 204 })
    }

    if (area === 'overview') {
      if (mock.failNextOverview > 0) {
        mock.failNextOverview -= 1
        return problem(route, 500)
      }
      const planned = mock.ideas.find((idea) => idea.status === 'Planned') ?? null
      const done = mock.ideas.filter((idea) => idea.status === 'Done').sort((a, b) => (a.plannedFor ?? '') < (b.plannedFor ?? '') ? 1 : -1)[0]
      return route.fulfill({
        json: {
          info: infoView(mock),
          upcoming: mock.upcoming,
          recentTimeline: [...mock.entries].sort((a, b) => (a.date < b.date ? 1 : -1)).slice(0, 3).map(entryView),
          dateNightIdeasCount: mock.ideas.filter((idea) => idea.status === 'Idea').length,
          plannedDateNight: planned ? ideaView(planned) : null,
          lastDateNightAt: done?.plannedFor ?? null,
          sharedNotesCount: mock.notes.filter((note) => note.visibility === 'Shared').length,
        },
      })
    }

    if (area === 'timeline') {
      if (!id) {
        if (method === 'GET') {
          if (mock.failNextTimeline > 0) {
            mock.failNextTimeline -= 1
            return problem(route, 500)
          }
          const limit = Math.min(Number(url.searchParams.get('limit') ?? 20), 50)
          const start = Number(url.searchParams.get('cursor') ?? 0)
          const sorted = [...mock.entries].sort((a, b) => (a.date < b.date ? 1 : a.date > b.date ? -1 : 0))
          const slice = sorted.slice(start, start + limit)
          const items: unknown[] = slice.map((entry) => ({ type: 'entry', ...entryView(entry) }))
          if (url.searchParams.get('include') === 'milestones' && start === 0 && mock.startDate) {
            for (const milestone of infoView(mock).milestones.filter((m) => m.reached)) {
              items.push({ type: 'milestone', key: milestone.key, label: milestone.label, date: milestone.date })
            }
          }
          return route.fulfill({ json: { items, nextCursor: start + limit < sorted.length ? String(start + limit) : null } })
        }
        const errors = validateEntry(body!)
        if (errors) return problem(route, 400, 'validation_failed', errors)
        const created = seedEntry(mock, { title: String(body!.title).trim(), body: body!.body ?? null, date: body!.date, kind: body!.kind, mediaItemIds: body!.mediaItemIds ?? [], createdBy: profile.id })
        return route.fulfill({ status: 201, json: entryView(created) })
      }
      const entry = mock.entries.find((candidate) => candidate.id === id)
      if (!entry) return problem(route, 404, 'not_found')
      if (method === 'DELETE') {
        mock.entries = mock.entries.filter((candidate) => candidate !== entry)
        return route.fulfill({ status: 204 })
      }
      const errors = validateEntry(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      Object.assign(entry, { title: String(body!.title).trim(), body: body!.body ?? null, date: body!.date, kind: body!.kind, mediaItemIds: body!.mediaItemIds ?? [] })
      return route.fulfill({ json: entryView(entry) })
    }

    if (area === 'notes') {
      if (!id) {
        if (method === 'GET') {
          if (mock.failNextNotes > 0) {
            mock.failNextNotes -= 1
            return problem(route, 500)
          }
          return route.fulfill({ json: visibleNotes(mock).sort((a, b) => (a.createdAt < b.createdAt ? 1 : -1)).map(noteView) })
        }
        const errors = validateNote(body!)
        if (errors) return problem(route, 400, 'validation_failed', errors)
        const created = seedNote(mock, { owner: profile.id, title: body!.title ?? null, body: String(body!.body).trim(), visibility: body!.visibility, createdAt: new Date(coupleNow + (++counter) * 1000).toISOString() })
        return route.fulfill({ status: 201, json: noteView(created) })
      }
      const note = mock.notes.find((candidate) => candidate.id === id)
      // another member's private note does not exist as far as the API is concerned
      if (!note || (note.owner !== profile.id && note.visibility === 'Mine')) return problem(route, 404, 'not_found')
      if (note.owner !== profile.id) return problem(route, 403, 'forbidden')
      if (method === 'DELETE') {
        mock.notes = mock.notes.filter((candidate) => candidate !== note)
        return route.fulfill({ status: 204 })
      }
      const errors = validateNote(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      Object.assign(note, { title: body!.title ?? null, body: String(body!.body).trim(), visibility: body!.visibility })
      return route.fulfill({ json: noteView(note) })
    }

    if (area === 'date-nights') {
      if (id === 'random') {
        const open = mock.ideas.filter((idea) => idea.status === 'Idea')
        return open.length ? route.fulfill({ json: ideaView(open[0]!) }) : route.fulfill({ status: 204 })
      }
      if (!id) {
        if (method === 'GET') {
          if (mock.failNextIdeas > 0) {
            mock.failNextIdeas -= 1
            return problem(route, 500)
          }
          return route.fulfill({ json: mock.ideas.map(ideaView) })
        }
        const errors = validateIdea(body!)
        if (errors) return problem(route, 400, 'validation_failed', errors)
        const created = seedIdea(mock, { title: String(body!.title).trim(), notes: body!.notes ?? null, location: body!.location ?? null, estimatedCostCents: body!.estimatedCostCents ?? null })
        return route.fulfill({ status: 201, json: ideaView(created) })
      }
      const idea = mock.ideas.find((candidate) => candidate.id === id)
      if (!idea) return problem(route, 404, 'not_found')
      if (action === 'plan') {
        if (!body!.startsAt || !body!.timeZone) return problem(route, 400, 'validation_failed', { startsAt: ['Enter a valid time.'] })
        Object.assign(idea, { status: 'Planned', plannedFor: body!.startsAt, eventId: `event-${idea.id}` })
        return route.fulfill({ json: ideaView(idea) })
      }
      if (action === 'done') {
        Object.assign(idea, { status: 'Done', rating: body!.rating ?? null })
        return route.fulfill({ json: ideaView(idea) })
      }
      if (method === 'DELETE') {
        mock.ideas = mock.ideas.filter((candidate) => candidate !== idea)
        return route.fulfill({ status: 204 })
      }
      const errors = validateIdea(body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      Object.assign(idea, { title: String(body!.title).trim(), notes: body!.notes ?? null, location: body!.location ?? null, estimatedCostCents: body!.estimatedCostCents ?? null })
      return route.fulfill({ json: ideaView(idea) })
    }

    return problem(route, 404, 'not_found')
  })
  return mock
}
