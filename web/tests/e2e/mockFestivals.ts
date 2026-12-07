import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie } from './mockFeed'

/* Stateful fake of the Festivals API (see the Trips contract). Clashes are computed like the server does: acts I want that overlap. */

export interface StoredAct {
  id: string
  name: string
  stage: string | null
  startsAt: string
  endsAt: string | null
  notes: string | null
  wanted: Set<string>
}

export interface StoredFestival {
  id: string
  name: string
  location: string | null
  startDate: string
  endDate: string
  url: string | null
  notes: string | null
  createdBy: typeof jamie
  acts: StoredAct[]
}

export interface FestivalsMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  festivals: StoredFestival[]
  calls: { method: string, path: string, body: unknown, query: string }[]
  failNextSchedule: number
  failNextGroup: number
  forceError: { match: RegExp, status: number, code?: string } | null
}

let counter = 0

export function newFestivalsMock(myRole: FestivalsMock['myRole'] = 'Member', spaceId = 's1'): FestivalsMock {
  return { spaceId, myRole, festivals: [], calls: [], failNextSchedule: 0, failNextGroup: 0, forceError: null }
}

export function seedFestival(mock: FestivalsMock, input: Partial<StoredFestival> = {}): StoredFestival {
  const festival: StoredFestival = {
    id: input.id ?? `fest-${++counter}`,
    name: input.name ?? 'Summer Beats',
    location: input.location ?? null,
    startDate: input.startDate ?? '2026-08-07',
    endDate: input.endDate ?? '2026-08-09',
    url: input.url ?? null,
    notes: input.notes ?? null,
    createdBy: input.createdBy ?? jamie,
    acts: input.acts ?? [],
  }
  mock.festivals.push(festival)
  return festival
}

export function seedAct(festival: StoredFestival, input: Partial<StoredAct> = {}): StoredAct {
  const act: StoredAct = {
    id: input.id ?? `act-${++counter}`,
    name: input.name ?? 'Opening act',
    stage: input.stage ?? null,
    startsAt: input.startsAt ?? '2026-08-07T16:00:00Z',
    endsAt: input.endsAt ?? null,
    notes: input.notes ?? null,
    wanted: input.wanted ?? new Set(),
  }
  festival.acts.push(act)
  return act
}

const range = (act: StoredAct) => {
  const start = Date.parse(act.startsAt)
  return { start, end: act.endsAt ? Date.parse(act.endsAt) : start + 3_600_000 }
}
const overlaps = (a: StoredAct, b: StoredAct) => range(a).start < range(b).end && range(b).start < range(a).end

function actView(festival: StoredFestival, act: StoredAct) {
  const mine = act.wanted.has(profile.id)
  return {
    id: act.id,
    festivalId: festival.id,
    name: act.name,
    stage: act.stage,
    startsAt: act.startsAt,
    endsAt: act.endsAt,
    notes: act.notes,
    wantCount: act.wanted.size,
    wantedByMe: mine,
    clashes: mine ? festival.acts.filter((other) => other !== act && other.wanted.has(profile.id) && overlaps(act, other)).map((other) => other.id) : [],
  }
}

function festivalView(festival: StoredFestival) {
  return {
    id: festival.id,
    spaceId: 's1',
    tripId: null,
    name: festival.name,
    location: festival.location,
    startDate: festival.startDate,
    endDate: festival.endDate,
    url: festival.url,
    notes: festival.notes,
    createdBy: { userId: festival.createdBy.userId, displayName: festival.createdBy.displayName, hasAvatar: false, isFormerMember: false },
    createdAt: '2026-07-01T10:00:00Z',
    acts: festival.acts.length,
    myActs: festival.acts.filter((act) => act.wanted.has(profile.id)).length,
  }
}

const problem = (route: Route, status: number, code?: string, errors?: Record<string, string[]>) =>
  route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })

const dayDiff = (a: string, b: string) => Math.round((Date.parse(`${b}T00:00:00Z`) - Date.parse(`${a}T00:00:00Z`)) / 86_400_000)

export async function mockFestivalsApi(page: Page, mock: FestivalsMock): Promise<FestivalsMock> {
  await page.route(/\/api\/spaces\/[^/]+\/festivals(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , festivalId, sub, actId, action] = parts
    const body = request.postData() ? (request.postDataJSON() as Record<string, unknown>) : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) return problem(route, mock.forceError.status, mock.forceError.code)

    if (!festivalId) {
      if (method === 'GET') return route.fulfill({ json: { items: mock.festivals.map(festivalView), nextCursor: null } })
      const errors: Record<string, string[]> = {}
      if (!String(body?.name ?? '').trim()) errors.name = ['The name is required.']
      if (body?.startDate && body?.endDate && dayDiff(String(body.startDate), String(body.endDate)) + 1 > 14) errors.endDate = ['A festival can last at most 14 days.']
      if (Object.keys(errors).length) return problem(route, 400, 'validation_failed', errors)
      const created = seedFestival(mock, { id: `fest-new-${++counter}`, name: String(body!.name).trim(), location: (body!.location as string) ?? null, startDate: String(body!.startDate), endDate: String(body!.endDate), url: (body!.url as string) ?? null, notes: (body!.notes as string) ?? null })
      return route.fulfill({ status: 201, json: festivalView(created) })
    }

    const festival = mock.festivals.find((entry) => entry.id === festivalId)
    if (!festival) return problem(route, 404, 'not_found')

    if (!sub) {
      if (method === 'GET') return route.fulfill({ json: festivalView(festival) })
      if (method === 'PUT') {
        Object.assign(festival, { name: String(body?.name ?? festival.name).trim(), location: body?.location ?? null, startDate: body?.startDate ?? festival.startDate, endDate: body?.endDate ?? festival.endDate, url: body?.url ?? null, notes: body?.notes ?? null })
        return route.fulfill({ json: festivalView(festival) })
      }
      mock.festivals = mock.festivals.filter((entry) => entry !== festival)
      return route.fulfill({ status: 204 })
    }

    if (sub === 'schedule') {
      if (mock.failNextSchedule > 0) {
        mock.failNextSchedule -= 1
        return problem(route, 500)
      }
      const mine = url.searchParams.get('mine') === 'true'
      const acts = festival.acts.filter((act) => !mine || act.wanted.has(profile.id)).sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))
      return route.fulfill({ json: acts.map((act) => actView(festival, act)) })
    }

    if (sub === 'group') {
      if (mock.failNextGroup > 0) {
        mock.failNextGroup -= 1
        return problem(route, 500)
      }
      const people = new Map([[profile.id, jamie], [alex.userId, alex]])
      return route.fulfill({ json: festival.acts.map((act) => ({ actId: act.id, users: [...act.wanted].flatMap((id) => (people.has(id) ? [{ ...people.get(id)!, isFormerMember: false }] : [])) })) })
    }

    if (sub === 'acts') {
      if (!actId) {
        const errors: Record<string, string[]> = {}
        if (!String(body?.name ?? '').trim()) errors.name = ['The name is required.']
        if (Object.keys(errors).length) return problem(route, 400, 'validation_failed', errors)
        const created = seedAct(festival, { id: `act-new-${++counter}`, name: String(body!.name).trim(), stage: (body!.stage as string) ?? null, startsAt: String(body!.startsAt), endsAt: (body!.endsAt as string) ?? null, notes: (body!.notes as string) ?? null })
        return route.fulfill({ status: 201, json: actView(festival, created) })
      }
      const act = festival.acts.find((entry) => entry.id === actId)
      if (!act) return problem(route, 404, 'not_found')
      if (action === 'want') {
        if (method === 'PUT') act.wanted.add(profile.id)
        else act.wanted.delete(profile.id)
        return route.fulfill({ json: actView(festival, act) })
      }
      if (method === 'PUT') {
        Object.assign(act, { name: String(body?.name ?? act.name).trim(), stage: body?.stage ?? null, startsAt: body?.startsAt ?? act.startsAt, endsAt: body?.endsAt ?? null, notes: body?.notes ?? null })
        return route.fulfill({ json: actView(festival, act) })
      }
      festival.acts = festival.acts.filter((entry) => entry !== act)
      return route.fulfill({ status: 204 })
    }
    return problem(route, 404, 'not_found')
  })
  return mock
}

export { alex, jamie }
