import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'
import { alex, jamie, sam } from './mockFeed'

/*
 * Stateful fake of the Polls API. Result numbers are derived from a vote ledger (option id -> set of
 * user ids) with set arithmetic, deliberately unlike the arithmetic in app/utils/polls.ts, so the tests
 * notice when the web preview and the contract drift apart.
 */

export const pollsNow = Date.parse('2026-07-15T10:00:00Z')
export const formerPollUser = 'f0f0f0f0-0000-0000-0000-000000000009'

export interface StoredOption {
  id: string
  text: string | null
  date: string | null
}

export interface StoredPoll {
  id: string
  question: string
  description: string | null
  kind: 'Single' | 'Multiple'
  optionType: 'Text' | 'Date'
  options: StoredOption[]
  allowAddOptions: boolean
  anonymous: boolean
  closesAt: string | null
  closedAt: string | null
  createdBy: string
  createdAt: string
  ledger: Map<string, Set<string>>
}

export interface PollsCall {
  method: string
  path: string
  body: unknown
  query: string
}

export interface PollsMock {
  spaceId: string
  myRole: 'Owner' | 'Admin' | 'Member'
  now: number
  members: Map<string, string>
  polls: StoredPoll[]
  calls: PollsCall[]
  failNextList: number
  failNextVote: number
  /** milliseconds to hold back vote responses (to look at the optimistic state) */
  voteDelay: number
  forceError: { match: RegExp, status: number, code?: string, errors?: Record<string, string[]> } | null
  notified: string[]
}

let counter = 0

export function newPollsMock(myRole: PollsMock['myRole'] = 'Member', spaceId = 's1'): PollsMock {
  return {
    spaceId,
    myRole,
    now: pollsNow,
    members: new Map([[jamie.userId, 'Jamie'], [alex.userId, 'Alex'], [sam.userId, 'Sam']]),
    polls: [],
    calls: [],
    failNextList: 0,
    failNextVote: 0,
    voteDelay: 0,
    forceError: null,
    notified: [],
  }
}

export interface SeedPoll {
  id?: string
  question?: string
  description?: string | null
  kind?: StoredPoll['kind']
  optionType?: StoredPoll['optionType']
  options?: { id?: string, text?: string, date?: string, voters?: string[] }[]
  allowAddOptions?: boolean
  anonymous?: boolean
  closesAt?: string | null
  closedAt?: string | null
  createdBy?: string
  createdAt?: string
}

export function seedPoll(mock: PollsMock, input: SeedPoll = {}): StoredPoll {
  counter += 1
  const optionType = input.optionType ?? 'Text'
  const given = input.options ?? [{ text: 'Pizza' }, { text: 'Sushi' }]
  const poll: StoredPoll = {
    id: input.id ?? `poll-${counter}`,
    question: input.question ?? `Question ${counter}`,
    description: input.description ?? null,
    kind: input.kind ?? 'Single',
    optionType,
    options: [],
    allowAddOptions: input.allowAddOptions ?? false,
    anonymous: input.anonymous ?? false,
    closesAt: input.closesAt ?? null,
    closedAt: input.closedAt ?? null,
    createdBy: input.createdBy ?? alex.userId,
    createdAt: input.createdAt ?? new Date(mock.now - 86_400_000 + counter * 1000).toISOString(),
    ledger: new Map(),
  }
  given.forEach((option, index) => {
    const id = option.id ?? `${poll.id}-o${index + 1}`
    poll.options.push({ id, text: option.text ?? null, date: option.date ?? null })
    poll.ledger.set(id, new Set(option.voters ?? []))
  })
  mock.polls.push(poll)
  return poll
}

// ------------------------------------------------------------ views

function author(mock: PollsMock, userId: string) {
  const name = mock.members.get(userId)
  return name
    ? { userId, displayName: name, hasAvatar: false, isFormerMember: false }
    : { userId: null, displayName: 'Former member', hasAvatar: false, isFormerMember: true }
}

const canManage = (mock: PollsMock, poll: StoredPoll) => poll.createdBy === profile.id || mock.myRole !== 'Member'

function isClosed(mock: PollsMock, poll: StoredPoll): boolean {
  return poll.closedAt !== null || (poll.closesAt !== null && Date.parse(poll.closesAt) <= mock.now)
}

function everyVoter(poll: StoredPoll): Set<string> {
  return new Set([...poll.ledger.values()].flatMap((set) => [...set]))
}

export function pollView(mock: PollsMock, poll: StoredPoll) {
  const mine = poll.options.filter((option) => poll.ledger.get(option.id)!.has(profile.id)).map((option) => option.id)
  return {
    id: poll.id,
    spaceId: mock.spaceId,
    question: poll.question,
    description: poll.description,
    kind: poll.kind,
    optionType: poll.optionType,
    options: poll.options.map((option) => {
      const voters = [...poll.ledger.get(option.id)!]
      return {
        id: option.id,
        text: option.text,
        date: option.date,
        voteCount: voters.length,
        votedByMe: voters.includes(profile.id),
        voters: poll.anonymous ? [] : voters.slice(0, 50).map((userId) => author(mock, userId)),
      }
    }),
    allowAddOptions: poll.allowAddOptions,
    anonymous: poll.anonymous,
    closesAt: poll.closesAt,
    closedAt: poll.closedAt,
    isClosed: isClosed(mock, poll),
    totalVoters: everyVoter(poll).size,
    myOptionIds: mine,
    createdBy: author(mock, poll.createdBy),
    createdAt: poll.createdAt,
    canManage: canManage(mock, poll),
  }
}

// ------------------------------------------------------------ validation

type Body = Record<string, any>

function problem(route: Route, status: number, code?: string, errors?: Record<string, string[]>) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ ...(code ? { code } : {}), ...(errors ? { errors } : {}) }) })
}

function paginate<T>(items: T[], cursor: string | null, limit: number) {
  const start = cursor ? Number(cursor) : 0
  return { items: items.slice(start, start + limit), nextCursor: start + limit < items.length ? String(start + limit) : null }
}

function dayKey(ms: number): string {
  return new Date(ms).toISOString().slice(0, 10)
}

function dateProblem(mock: PollsMock, date: unknown): string | null {
  if (typeof date !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(date) || Number.isNaN(Date.parse(date))) return 'Enter a valid date.'
  if (date < '2000-01-01' || date < dayKey(mock.now - 86_400_000)) return 'The date is in the past.'
  return null
}

function validateCreate(mock: PollsMock, body: Body): Record<string, string[]> | null {
  const errors: Record<string, string[]> = {}
  const question = String(body.question ?? '').trim()
  if (!question || question.length > 200) errors.question = ['The question must be 1 to 200 characters.']
  if (body.description && String(body.description).length > 500) errors.description = ['The description is too long.']
  if (!['Single', 'Multiple'].includes(body.kind)) errors.kind = ['Unknown kind.']
  if (!['Text', 'Date'].includes(body.optionType)) errors.optionType = ['Unknown option type.']
  const options: Body[] = Array.isArray(body.options) ? body.options : []
  if (options.length < 2 || options.length > 12) errors.options = ['A poll needs 2 to 12 options.']
  else if (body.optionType === 'Text') {
    const texts = options.map((option) => String(option.text ?? '').trim().toLowerCase())
    if (texts.some((text) => !text || text.length > 100)) errors.options = ['Every option needs 1 to 100 characters.']
    else if (new Set(texts).size !== texts.length) errors.options = ['Options must be distinct.']
  }
  else if (body.optionType === 'Date') {
    const dates = options.map((option) => option.date)
    if (dates.some((date) => dateProblem(mock, date))) errors.options = ['Dates must be valid and not in the past.']
    else if (new Set(dates).size !== dates.length) errors.options = ['Dates must be distinct.']
  }
  if (body.closesAt !== undefined && body.closesAt !== null && !(Date.parse(body.closesAt) > mock.now)) errors.closesAt = ['The closing time must be in the future.']
  return Object.keys(errors).length ? errors : null
}

export async function mockPollsApi(page: Page, mock: PollsMock): Promise<PollsMock> {
  await page.route(/\/api\/spaces\/[^/]+\/polls(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const parts = url.pathname.replace(/^\/api\/spaces\//, '').split('/').map(decodeURIComponent)
    const [spaceId, , pollId, sub, subId] = parts
    const body: Body | undefined = request.postData() ? request.postDataJSON() : undefined
    const path = parts.slice(1).join('/')
    mock.calls.push({ method, path, body, query: url.search })
    if (spaceId !== mock.spaceId) return problem(route, 404, 'not_found')
    if (mock.forceError && mock.forceError.match.test(`${method} ${path}`)) {
      return problem(route, mock.forceError.status, mock.forceError.code, mock.forceError.errors)
    }

    if (!pollId) {
      if (method === 'GET') {
        if (mock.failNextList > 0) {
          mock.failNextList -= 1
          return problem(route, 500)
        }
        const status = url.searchParams.get('status') ?? 'open'
        const wanted = mock.polls.filter((poll) => status === 'all' || (status === 'closed') === isClosed(mock, poll))
        const ordered = [...wanted].sort((a, b) => (a.createdAt < b.createdAt ? 1 : a.createdAt > b.createdAt ? -1 : a.id < b.id ? -1 : 1))
        const limit = Math.min(Number(url.searchParams.get('limit') ?? 20), 50)
        const result = paginate(ordered, url.searchParams.get('cursor'), limit)
        return route.fulfill({ json: { items: result.items.map((poll) => pollView(mock, poll)), nextCursor: result.nextCursor } })
      }
      const errors = validateCreate(mock, body!)
      if (errors) return problem(route, 400, 'validation_failed', errors)
      counter += 1
      const created = seedPoll(mock, {
        id: `poll-${counter}`,
        question: String(body!.question).trim(),
        description: body!.description ? String(body!.description).trim() : null,
        kind: body!.kind,
        optionType: body!.optionType,
        options: (body!.options as Body[]).map((option) => (body!.optionType === 'Text' ? { text: String(option.text).trim() } : { date: option.date })),
        allowAddOptions: body!.allowAddOptions ?? false,
        anonymous: body!.anonymous ?? false,
        closesAt: body!.closesAt ?? null,
        createdBy: profile.id,
        createdAt: new Date(mock.now + counter * 1000).toISOString(),
      })
      mock.notified.push(created.id)
      return route.fulfill({ status: 201, json: pollView(mock, created) })
    }

    const poll = mock.polls.find((item) => item.id === pollId)
    if (!poll) return problem(route, 404, 'not_found')
    const manager = canManage(mock, poll)
    const closed = isClosed(mock, poll)

    if (!sub) {
      if (method === 'GET') return route.fulfill({ json: pollView(mock, poll) })
      if (!manager) return problem(route, 403, 'forbidden')
      if (method === 'DELETE') {
        mock.polls = mock.polls.filter((item) => item !== poll)
        return route.fulfill({ status: 204 })
      }
      const question = String(body!.question ?? '').trim()
      const errors: Record<string, string[]> = {}
      if (!question || question.length > 200) errors.question = ['The question must be 1 to 200 characters.']
      if (body!.description && String(body!.description).length > 500) errors.description = ['The description is too long.']
      if (body!.closesAt && !(Date.parse(body!.closesAt) > mock.now)) errors.closesAt = ['The closing time must be in the future.']
      if (Object.keys(errors).length) return problem(route, 400, 'validation_failed', errors)
      poll.question = question
      poll.description = body!.description ? String(body!.description).trim() : null
      poll.closesAt = body!.closesAt ?? null
      poll.allowAddOptions = body!.allowAddOptions ?? poll.allowAddOptions
      return route.fulfill({ json: pollView(mock, poll) })
    }

    if (sub === 'options' && !subId) {
      if (!(poll.allowAddOptions || manager)) return problem(route, 403, 'forbidden')
      if (closed) return problem(route, 409, 'poll_closed')
      if (poll.options.length >= 12) return problem(route, 409, 'too_many_options')
      const raw = poll.optionType === 'Text' ? String(body!.text ?? '').trim() : body!.date
      if (poll.optionType === 'Text') {
        if (!raw || raw.length > 100) return problem(route, 400, 'validation_failed', { text: ['Enter 1 to 100 characters.'] })
        if (poll.options.some((option) => (option.text ?? '').trim().toLowerCase() === raw.toLowerCase())) return problem(route, 400, 'validation_failed', { text: ['That option exists already.'] })
      }
      else {
        const issue = dateProblem(mock, raw)
        if (issue) return problem(route, 400, 'validation_failed', { date: [issue] })
        if (poll.options.some((option) => option.date === raw)) return problem(route, 400, 'validation_failed', { date: ['That date exists already.'] })
      }
      counter += 1
      const id = `${poll.id}-n${counter}`
      poll.options.push({ id, text: poll.optionType === 'Text' ? raw : null, date: poll.optionType === 'Date' ? raw : null })
      poll.ledger.set(id, new Set())
      return route.fulfill({ status: 201, json: pollView(mock, poll) })
    }

    if (sub === 'options' && subId) {
      if (!manager) return problem(route, 403, 'forbidden')
      const option = poll.options.find((item) => item.id === subId)
      if (!option) return problem(route, 404, 'not_found')
      if (poll.ledger.get(option.id)!.size > 0) return problem(route, 409, 'option_has_votes')
      if (poll.options.length <= 2) return problem(route, 409, 'min_options')
      poll.options = poll.options.filter((item) => item !== option)
      poll.ledger.delete(option.id)
      return route.fulfill({ json: pollView(mock, poll) })
    }

    if (sub === 'vote') {
      if (mock.voteDelay) await new Promise((resolve) => setTimeout(resolve, mock.voteDelay))
      if (mock.failNextVote > 0) {
        mock.failNextVote -= 1
        return problem(route, 500)
      }
      if (closed) return problem(route, 409, 'poll_closed')
      if (method === 'PUT') {
        const ids: unknown[] = Array.isArray(body!.optionIds) ? body!.optionIds : []
        const known = new Set(poll.options.map((option) => option.id))
        const distinct = new Set(ids)
        const shapeOk = poll.kind === 'Single' ? ids.length === 1 : ids.length >= 1 && distinct.size === ids.length
        if (!shapeOk || ids.some((id) => !known.has(String(id)))) return problem(route, 400, 'invalid_option')
        for (const set of poll.ledger.values()) set.delete(profile.id)
        for (const id of ids) poll.ledger.get(String(id))!.add(profile.id)
      }
      else {
        for (const set of poll.ledger.values()) set.delete(profile.id)
      }
      return route.fulfill({ json: pollView(mock, poll) })
    }

    if (sub === 'close' || sub === 'reopen') {
      if (!manager) return problem(route, 403, 'forbidden')
      if (sub === 'close') poll.closedAt = poll.closedAt ?? new Date(mock.now).toISOString()
      else {
        poll.closedAt = null
        if (poll.closesAt && Date.parse(poll.closesAt) <= mock.now) poll.closesAt = null
      }
      return route.fulfill({ json: pollView(mock, poll) })
    }

    return problem(route, 404, 'not_found')
  })
  return mock
}
