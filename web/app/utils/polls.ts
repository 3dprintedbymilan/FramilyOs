import type { ExpenseAuthor } from './expenses'
import { addDays, localTimeZone, todayKey, utcToZonedWall, zonedWallToUtc } from './events'
import { isRealDay } from './quotes'

export type PollAuthor = ExpenseAuthor
export type PollKind = 'Single' | 'Multiple'
export type PollOptionType = 'Text' | 'Date'
export type PollStatus = 'open' | 'closed'

export const pollKinds: readonly PollKind[] = ['Single', 'Multiple']
export const pollOptionTypes: readonly PollOptionType[] = ['Text', 'Date']

export const minPollOptions = 2
export const maxPollOptions = 12
export const maxPollQuestion = 200
export const maxPollDescription = 500
export const maxPollOptionText = 100

export interface PollOption {
  id: string
  text: string | null
  date: string | null
  voteCount: number
  votedByMe: boolean
  voters: PollAuthor[]
}

export interface Poll {
  id: string
  spaceId: string
  question: string
  description: string | null
  kind: PollKind
  optionType: PollOptionType
  options: PollOption[]
  allowAddOptions: boolean
  anonymous: boolean
  closesAt: string | null
  closedAt: string | null
  isClosed: boolean
  totalVoters: number
  myOptionIds: string[]
  createdBy: PollAuthor
  createdAt: string
  canManage: boolean
}

export interface PollBody {
  question: string
  description?: string
  kind: PollKind
  optionType: PollOptionType
  options: { text?: string, date?: string }[]
  allowAddOptions: boolean
  anonymous: boolean
  closesAt?: string
}

/* ---------- results ---------- */

export function percentOf(voteCount: number, totalVoters: number): number {
  if (!Number.isFinite(voteCount) || !Number.isFinite(totalVoters) || totalVoters <= 0 || voteCount <= 0) return 0
  return Math.min(100, Math.round((voteCount / totalVoters) * 100))
}

export interface ResultRow {
  option: PollOption
  percent: number
  mine: boolean
  winner: boolean
}

/** Ids of the options with the most votes; empty while nobody voted. */
export function winnerIds(options: readonly Pick<PollOption, 'id' | 'voteCount'>[]): string[] {
  const best = options.reduce((max, option) => Math.max(max, option.voteCount), 0)
  return best > 0 ? options.filter((option) => option.voteCount === best).map((option) => option.id) : []
}

/** Rows with percentages of voters (so a Multiple poll may add up to more than 100) and winners once closed. */
export function resultRows(poll: Pick<Poll, 'options' | 'totalVoters' | 'isClosed' | 'myOptionIds'>): ResultRow[] {
  const winners = poll.isClosed ? new Set(winnerIds(poll.options)) : new Set<string>()
  return poll.options.map((option) => ({
    option,
    percent: percentOf(option.voteCount, poll.totalVoters),
    mine: option.votedByMe || poll.myOptionIds.includes(option.id),
    winner: winners.has(option.id),
  }))
}

/** Optimistic local result of replacing my choice, mirroring what the server will return. */
export function applyVote(poll: Poll, optionIds: readonly string[], me: PollAuthor): Poll {
  const next = new Set(optionIds)
  const hadVoted = poll.myOptionIds.length > 0
  const hasVoted = next.size > 0
  const options = poll.options.map((option) => {
    const was = poll.myOptionIds.includes(option.id) || option.votedByMe
    const now = next.has(option.id)
    if (was === now) return option
    let voters = option.voters
    if (!poll.anonymous) {
      voters = now
        ? [...option.voters, me].slice(0, 50)
        : option.voters.filter((voter) => !(voter.userId && voter.userId === me.userId))
    }
    return { ...option, voteCount: Math.max(0, option.voteCount + (now ? 1 : -1)), votedByMe: now, voters }
  })
  const totalVoters = Math.max(0, poll.totalVoters + (hasVoted ? 1 : 0) - (hadVoted ? 1 : 0))
  return { ...poll, options, totalVoters, myOptionIds: [...next] }
}

/** The choice after the user toggled one option. Single polls always hold exactly the picked option. */
export function nextSelection(kind: PollKind, current: readonly string[], optionId: string, checked: boolean): string[] {
  if (kind === 'Single') return checked ? [optionId] : []
  const set = new Set(current)
  if (checked) set.add(optionId)
  else set.delete(optionId)
  return [...set]
}

export function canAddOption(poll: Pick<Poll, 'allowAddOptions' | 'canManage' | 'isClosed' | 'options'>): boolean {
  return !poll.isClosed && poll.options.length < maxPollOptions && (poll.allowAddOptions || poll.canManage)
}

export function canRemoveOption(poll: Pick<Poll, 'canManage' | 'isClosed' | 'options'>, option: Pick<PollOption, 'voteCount'>): boolean {
  return poll.canManage && !poll.isClosed && option.voteCount === 0 && poll.options.length > minPollOptions
}

/* ---------- display ---------- */

export function formatPollDate(date: string, locale: string): string {
  const parsed = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date)
  if (!parsed) return date
  const instant = Date.UTC(Number(parsed[1]), Number(parsed[2]) - 1, Number(parsed[3]))
  try {
    return new Intl.DateTimeFormat(locale, { weekday: 'short', day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' }).format(instant)
  }
  catch {
    return date
  }
}

export function optionLabel(option: Pick<PollOption, 'text' | 'date'>, locale: string): string {
  if (option.date) return formatPollDate(option.date, locale)
  return option.text ?? ''
}

export function formatShare(percent: number, locale: string): string {
  try {
    return new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits: 0 }).format(percent / 100)
  }
  catch {
    return `${percent}%`
  }
}

export function formatMoment(iso: string, locale: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return ''
  try {
    return new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short' }).format(date)
  }
  catch {
    return iso
  }
}

export type ClosingInfo =
  | { kind: 'none' }
  | { kind: 'closesAt', at: string }
  | { kind: 'closedAt', at: string }

/** What to say about the end of the poll: when it closes, or when it closed. */
export function closingInfo(poll: Pick<Poll, 'isClosed' | 'closesAt' | 'closedAt'>): ClosingInfo {
  if (poll.isClosed) {
    const at = poll.closedAt ?? poll.closesAt
    return at ? { kind: 'closedAt', at } : { kind: 'none' }
  }
  return poll.closesAt ? { kind: 'closesAt', at: poll.closesAt } : { kind: 'none' }
}

const errorKeys: Record<string, string> = {
  poll_closed: 'polls.errors.pollClosed',
  invalid_option: 'polls.errors.invalidOption',
  too_many_options: 'polls.errors.tooManyOptions',
  option_has_votes: 'polls.errors.optionHasVotes',
  min_options: 'polls.errors.minOptions',
}

export function pollErrorKey(error: { status: number, code?: string }, fallback = 'polls.errors.generic'): string {
  if (error.code && errorKeys[error.code]) return errorKeys[error.code]!
  if (error.status === 403) return 'polls.errors.forbidden'
  if (error.status === 404) return 'polls.errors.notFound'
  return fallback
}

/* ---------- form ---------- */

export interface PollFormState {
  question: string
  description: string
  kind: PollKind
  optionType: PollOptionType
  options: string[]
  allowAddOptions: boolean
  anonymous: boolean
  closesAt: string
}

export type PollFormErrors = Partial<Record<'question' | 'description' | 'options' | 'closesAt', string>> & { option?: Record<number, string> }

export function defaultPollForm(): PollFormState {
  return { question: '', description: '', kind: 'Single', optionType: 'Text', options: ['', ''], allowAddOptions: false, anonymous: false, closesAt: '' }
}

export function normalizeOptionText(value: string): string {
  return value.trim().toLowerCase()
}

/** Returns i18n keys per field; empty when the form can be sent. */
export function validatePollForm(form: PollFormState, now: Date = new Date(), timeZone: string = localTimeZone()): PollFormErrors {
  const errors: PollFormErrors = {}
  const question = form.question.trim()
  if (!question) errors.question = 'polls.form.validation.questionRequired'
  else if (question.length > maxPollQuestion) errors.question = 'polls.form.validation.questionTooLong'
  if (form.description.trim().length > maxPollDescription) errors.description = 'polls.form.validation.descriptionTooLong'

  const option: Record<number, string> = {}
  const seen = new Set<string>()
  const earliest = addDays(todayKey(now, timeZone), -1)
  form.options.forEach((raw, index) => {
    const value = form.optionType === 'Text' ? raw.trim() : raw
    if (!value) {
      option[index] = form.optionType === 'Text' ? 'polls.form.validation.optionRequired' : 'polls.form.validation.dateRequired'
      return
    }
    if (form.optionType === 'Text') {
      if (value.length > maxPollOptionText) option[index] = 'polls.form.validation.optionTooLong'
    }
    else if (!isRealDay(value)) {
      option[index] = 'polls.form.validation.dateInvalid'
      return
    }
    else if (value < '2000-01-01' || value < earliest) {
      option[index] = 'polls.form.validation.datePast'
    }
    const key = form.optionType === 'Text' ? normalizeOptionText(value) : value
    if (seen.has(key) && !option[index]) option[index] = form.optionType === 'Text' ? 'polls.form.validation.optionDuplicate' : 'polls.form.validation.dateDuplicate'
    seen.add(key)
  })
  if (Object.keys(option).length) errors.option = option
  if (form.options.length < minPollOptions) errors.options = 'polls.form.validation.optionsMin'
  else if (form.options.length > maxPollOptions) errors.options = 'polls.form.validation.optionsMax'

  if (form.closesAt.trim()) {
    const iso = zonedWallToUtc(form.closesAt, timeZone)
    if (iso === null) errors.closesAt = 'polls.form.validation.closesAtInvalid'
    else if (Date.parse(iso) <= now.getTime()) errors.closesAt = 'polls.form.validation.closesAtPast'
  }
  return errors
}

export function hasPollErrors(errors: PollFormErrors): boolean {
  return Object.keys(errors).length > 0
}

export function closesAtToIso(wall: string, timeZone: string = localTimeZone()): string | null {
  return wall.trim() ? zonedWallToUtc(wall, timeZone) : null
}

export function closesAtToWall(iso: string | null, timeZone: string = localTimeZone()): string {
  return iso ? utcToZonedWall(iso, timeZone) : ''
}

export function buildPollBody(form: PollFormState, timeZone: string = localTimeZone()): PollBody {
  const body: PollBody = {
    question: form.question.trim(),
    kind: form.kind,
    optionType: form.optionType,
    options: form.options.map((value) => (form.optionType === 'Text' ? { text: value.trim() } : { date: value })),
    allowAddOptions: form.allowAddOptions,
    anonymous: form.anonymous,
  }
  const description = form.description.trim()
  if (description) body.description = description
  const closesAt = closesAtToIso(form.closesAt, timeZone)
  if (closesAt) body.closesAt = closesAt
  return body
}

export interface PollEditBody {
  question: string
  description?: string
  closesAt: string | null
  allowAddOptions: boolean
}

export function buildPollEditBody(form: Pick<PollFormState, 'question' | 'description' | 'closesAt' | 'allowAddOptions'>, timeZone: string = localTimeZone()): PollEditBody {
  const body: PollEditBody = {
    question: form.question.trim(),
    closesAt: closesAtToIso(form.closesAt, timeZone),
    allowAddOptions: form.allowAddOptions,
  }
  const description = form.description.trim()
  if (description) body.description = description
  return body
}

/** Maps a server validation field name (options[0].text, options, ...) to a form error slot. */
export function serverFieldToSlot(field: string): 'question' | 'description' | 'closesAt' | 'options' | null {
  const name = field.toLowerCase()
  if (name === 'question') return 'question'
  if (name === 'description') return 'description'
  if (name === 'closesat') return 'closesAt'
  if (name.startsWith('options')) return 'options'
  return null
}
