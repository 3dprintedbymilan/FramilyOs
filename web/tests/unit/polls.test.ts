import { describe, expect, it } from 'vitest'
import en from '../../i18n/locales/en.json'
import nl from '../../i18n/locales/nl.json'
import {
  applyVote,
  buildPollBody,
  buildPollEditBody,
  canAddOption,
  canRemoveOption,
  closesAtToIso,
  closesAtToWall,
  closingInfo,
  defaultPollForm,
  formatPollDate,
  formatShare,
  hasPollErrors,
  nextSelection,
  optionLabel,
  percentOf,
  pollErrorKey,
  resultRows,
  serverFieldToSlot,
  validatePollForm,
  winnerIds,
} from '../../app/utils/polls'
import type { Poll, PollAuthor, PollFormState, PollOption } from '../../app/utils/polls'

const me: PollAuthor = { userId: 'me', displayName: 'Jamie', hasAvatar: false, isFormerMember: false }
const other: PollAuthor = { userId: 'alex', displayName: 'Alex', hasAvatar: false, isFormerMember: false }

function option(id: string, voteCount: number, extra: Partial<PollOption> = {}): PollOption {
  return { id, text: id.toUpperCase(), date: null, voteCount, votedByMe: false, voters: [], ...extra }
}

function poll(extra: Partial<Poll> = {}): Poll {
  return {
    id: 'p',
    spaceId: 's',
    question: 'Q',
    description: null,
    kind: 'Single',
    optionType: 'Text',
    options: [option('a', 2, { voters: [other, other] }), option('b', 0)],
    allowAddOptions: false,
    anonymous: false,
    closesAt: null,
    closedAt: null,
    isClosed: false,
    totalVoters: 2,
    myOptionIds: [],
    createdBy: other,
    createdAt: '2026-07-01T00:00:00Z',
    canManage: false,
    ...extra,
  }
}

const now = new Date('2026-07-15T10:00:00Z')
const zone = 'Europe/Brussels'

describe('percentOf', () => {
  it('rounds to whole percents of voters', () => {
    expect(percentOf(1, 3)).toBe(33)
    expect(percentOf(2, 3)).toBe(67)
    expect(percentOf(3, 3)).toBe(100)
    expect(percentOf(1, 8)).toBe(13)
  })

  it('is zero without votes or voters and never leaves 0..100', () => {
    expect(percentOf(0, 5)).toBe(0)
    expect(percentOf(3, 0)).toBe(0)
    expect(percentOf(-1, 5)).toBe(0)
    expect(percentOf(Number.NaN, 5)).toBe(0)
    expect(percentOf(7, 5)).toBe(100)
  })
})

describe('winners and rows', () => {
  it('finds the single winner', () => {
    expect(winnerIds([option('a', 3), option('b', 1)])).toEqual(['a'])
  })

  it('returns every option on a tie', () => {
    expect(winnerIds([option('a', 2), option('b', 2), option('c', 1)])).toEqual(['a', 'b'])
  })

  it('has no winner without votes', () => {
    expect(winnerIds([option('a', 0), option('b', 0)])).toEqual([])
    expect(winnerIds([])).toEqual([])
  })

  it('only highlights winners once the poll is closed', () => {
    const open = resultRows(poll({ options: [option('a', 2), option('b', 1)], totalVoters: 3 }))
    expect(open.map((row) => row.winner)).toEqual([false, false])
    const closed = resultRows(poll({ isClosed: true, options: [option('a', 2), option('b', 1)], totalVoters: 3 }))
    expect(closed.map((row) => row.winner)).toEqual([true, false])
    expect(closed.map((row) => row.percent)).toEqual([67, 33])
  })

  it('marks my choice from either field', () => {
    const rows = resultRows(poll({ myOptionIds: ['b'], options: [option('a', 1, { votedByMe: true }), option('b', 1), option('c', 0)], totalVoters: 2 }))
    expect(rows.map((row) => row.mine)).toEqual([true, true, false])
  })

  it('lets a multiple choice poll add up to more than 100 percent', () => {
    const rows = resultRows(poll({ kind: 'Multiple', options: [option('a', 2), option('b', 2)], totalVoters: 2 }))
    expect(rows.map((row) => row.percent)).toEqual([100, 100])
  })
})

describe('applyVote', () => {
  it('adds a first vote', () => {
    const next = applyVote(poll(), ['b'], me)
    expect(next.options.map((o) => o.voteCount)).toEqual([2, 1])
    expect(next.totalVoters).toBe(3)
    expect(next.myOptionIds).toEqual(['b'])
    expect(next.options[1]!.votedByMe).toBe(true)
    expect(next.options[1]!.voters).toEqual([me])
  })

  it('moves a vote between options without changing the number of voters', () => {
    const start = applyVote(poll(), ['a'], me)
    const moved = applyVote(start, ['b'], me)
    expect(moved.options.map((o) => o.voteCount)).toEqual([2, 1])
    expect(moved.totalVoters).toBe(3)
    expect(moved.options[0]!.voters.some((voter) => voter.userId === 'me')).toBe(false)
    expect(moved.options[1]!.voters).toEqual([me])
  })

  it('clears a vote', () => {
    const voted = applyVote(poll(), ['a'], me)
    const cleared = applyVote(voted, [], me)
    expect(cleared.options.map((o) => o.voteCount)).toEqual([2, 0])
    expect(cleared.totalVoters).toBe(2)
    expect(cleared.myOptionIds).toEqual([])
    expect(cleared.options.every((o) => !o.votedByMe)).toBe(true)
  })

  it('handles several options for multiple choice', () => {
    const base = poll({ kind: 'Multiple', options: [option('a', 1), option('b', 1), option('c', 0)], totalVoters: 1 })
    const next = applyVote(base, ['a', 'c'], me)
    expect(next.options.map((o) => o.voteCount)).toEqual([2, 1, 1])
    expect(next.totalVoters).toBe(2)
    const fewer = applyVote(next, ['c'], me)
    expect(fewer.options.map((o) => o.voteCount)).toEqual([1, 1, 1])
    expect(fewer.totalVoters).toBe(2)
  })

  it('does not list voters for anonymous polls and does not mutate the input', () => {
    const base = poll({ anonymous: true, options: [option('a', 1), option('b', 0)], totalVoters: 1 })
    const next = applyVote(base, ['b'], me)
    expect(next.options[1]!.voters).toEqual([])
    expect(base.options[1]!.voteCount).toBe(0)
    expect(base.myOptionIds).toEqual([])
  })

  it('never goes below zero', () => {
    const odd = poll({ myOptionIds: ['b'], options: [option('a', 0), option('b', 0)], totalVoters: 0 })
    const next = applyVote(odd, [], me)
    expect(next.options.map((o) => o.voteCount)).toEqual([0, 0])
    expect(next.totalVoters).toBe(0)
  })
})

describe('nextSelection', () => {
  it('keeps exactly one option for single choice', () => {
    expect(nextSelection('Single', ['a'], 'b', true)).toEqual(['b'])
    expect(nextSelection('Single', ['a'], 'a', false)).toEqual([])
  })

  it('adds and removes for multiple choice', () => {
    expect(nextSelection('Multiple', ['a'], 'b', true)).toEqual(['a', 'b'])
    expect(nextSelection('Multiple', ['a', 'b'], 'a', false)).toEqual(['b'])
    expect(nextSelection('Multiple', ['a'], 'a', true)).toEqual(['a'])
  })
})

describe('option rules', () => {
  const base = { allowAddOptions: false, canManage: false, isClosed: false, options: [option('a', 0), option('b', 0)] }

  it('lets members add only when allowed, managers always, nobody when closed or full', () => {
    expect(canAddOption(base)).toBe(false)
    expect(canAddOption({ ...base, allowAddOptions: true })).toBe(true)
    expect(canAddOption({ ...base, canManage: true })).toBe(true)
    expect(canAddOption({ ...base, canManage: true, isClosed: true })).toBe(false)
    expect(canAddOption({ ...base, canManage: true, options: Array.from({ length: 12 }, (_, i) => option(String(i), 0)) })).toBe(false)
  })

  it('removes only unvoted options of an open poll while at least two remain', () => {
    const three = { canManage: true, isClosed: false, options: [option('a', 0), option('b', 0), option('c', 1)] }
    expect(canRemoveOption(three, three.options[0]!)).toBe(true)
    expect(canRemoveOption(three, three.options[2]!)).toBe(false)
    expect(canRemoveOption({ ...three, canManage: false }, three.options[0]!)).toBe(false)
    expect(canRemoveOption({ ...three, isClosed: true }, three.options[0]!)).toBe(false)
    expect(canRemoveOption({ ...three, options: three.options.slice(0, 2) }, three.options[0]!)).toBe(false)
  })
})

describe('display helpers', () => {
  it('formats dates per locale in UTC', () => {
    expect(formatPollDate('2026-08-01', 'en-GB')).toMatch(/Sat.* 1 August 2026/)
    expect(formatPollDate('2026-08-01', 'nl-BE')).toMatch(/1 augustus 2026/)
    expect(formatPollDate('not a date', 'en-GB')).toBe('not a date')
  })

  it('labels options by text or date', () => {
    expect(optionLabel({ text: 'Pizza', date: null }, 'en-GB')).toBe('Pizza')
    expect(optionLabel({ text: null, date: '2026-08-01' }, 'en-GB')).toContain('2026')
    expect(optionLabel({ text: null, date: null }, 'en-GB')).toBe('')
  })

  it('formats shares with the locale', () => {
    expect(formatShare(67, 'en-GB')).toBe('67%')
    expect(formatShare(0, 'nl-BE')).toBe('0%')
  })

  it('describes the end of a poll', () => {
    expect(closingInfo({ isClosed: false, closesAt: null, closedAt: null })).toEqual({ kind: 'none' })
    expect(closingInfo({ isClosed: false, closesAt: '2026-08-01T10:00:00Z', closedAt: null })).toEqual({ kind: 'closesAt', at: '2026-08-01T10:00:00Z' })
    expect(closingInfo({ isClosed: true, closesAt: '2026-08-01T10:00:00Z', closedAt: '2026-07-20T10:00:00Z' })).toEqual({ kind: 'closedAt', at: '2026-07-20T10:00:00Z' })
    expect(closingInfo({ isClosed: true, closesAt: '2026-07-01T10:00:00Z', closedAt: null })).toEqual({ kind: 'closedAt', at: '2026-07-01T10:00:00Z' })
    expect(closingInfo({ isClosed: true, closesAt: null, closedAt: null })).toEqual({ kind: 'none' })
  })
})

describe('error mapping', () => {
  it('maps contract codes to friendly keys that exist in both languages', () => {
    const keys = [
      pollErrorKey({ status: 409, code: 'poll_closed' }),
      pollErrorKey({ status: 400, code: 'invalid_option' }),
      pollErrorKey({ status: 409, code: 'too_many_options' }),
      pollErrorKey({ status: 409, code: 'option_has_votes' }),
      pollErrorKey({ status: 409, code: 'min_options' }),
      pollErrorKey({ status: 403 }),
      pollErrorKey({ status: 404 }),
      pollErrorKey({ status: 500 }),
      pollErrorKey({ status: 500 }, 'polls.errors.voteFailed'),
    ]
    expect(new Set(keys).size).toBe(9)
    for (const key of keys) {
      for (const messages of [en, nl]) {
        const value = key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown>)[part], messages)
        expect(value, key).toBeTruthy()
      }
    }
  })

  it('maps server fields to form slots', () => {
    expect(serverFieldToSlot('question')).toBe('question')
    expect(serverFieldToSlot('Description')).toBe('description')
    expect(serverFieldToSlot('closesAt')).toBe('closesAt')
    expect(serverFieldToSlot('options[1].text')).toBe('options')
    expect(serverFieldToSlot('whatever')).toBeNull()
  })
})

describe('validatePollForm', () => {
  const valid = (extra: Partial<PollFormState> = {}): PollFormState => ({ ...defaultPollForm(), question: 'Where?', options: ['Pizza', 'Sushi'], ...extra })

  it('accepts a valid text poll', () => {
    expect(hasPollErrors(validatePollForm(valid(), now, zone))).toBe(false)
  })

  it('requires a question within 200 characters', () => {
    expect(validatePollForm(valid({ question: '  ' }), now, zone).question).toBe('polls.form.validation.questionRequired')
    expect(validatePollForm(valid({ question: 'x'.repeat(201) }), now, zone).question).toBe('polls.form.validation.questionTooLong')
    expect(validatePollForm(valid({ question: 'x'.repeat(200) }), now, zone).question).toBeUndefined()
    expect(validatePollForm(valid({ description: 'x'.repeat(501) }), now, zone).description).toBe('polls.form.validation.descriptionTooLong')
  })

  it('checks the number of options', () => {
    expect(validatePollForm(valid({ options: ['A'] }), now, zone).options).toBe('polls.form.validation.optionsMin')
    expect(validatePollForm(valid({ options: Array.from({ length: 13 }, (_, i) => `O${i}`) }), now, zone).options).toBe('polls.form.validation.optionsMax')
    expect(validatePollForm(valid({ options: Array.from({ length: 12 }, (_, i) => `O${i}`) }), now, zone).options).toBeUndefined()
  })

  it('flags empty, long and duplicate texts per option', () => {
    const errors = validatePollForm(valid({ options: ['Pizza', ' ', 'pizza ', 'y'.repeat(101), 'Ok'] }), now, zone)
    expect(errors.option).toEqual({
      1: 'polls.form.validation.optionRequired',
      2: 'polls.form.validation.optionDuplicate',
      3: 'polls.form.validation.optionTooLong',
    })
  })

  it('validates dates: valid, past, old, duplicate', () => {
    const base = valid({ optionType: 'Date' })
    expect(hasPollErrors(validatePollForm({ ...base, options: ['2026-07-14', '2026-08-01'] }, now, zone))).toBe(false)
    const errors = validatePollForm({ ...base, options: ['2026-07-13', '', '2026-13-45', '2026-08-01', '2026-08-01'] }, now, zone)
    expect(errors.option).toEqual({
      0: 'polls.form.validation.datePast',
      1: 'polls.form.validation.dateRequired',
      2: 'polls.form.validation.dateInvalid',
      4: 'polls.form.validation.dateDuplicate',
    })
  })

  it('uses the given time zone for what counts as the past', () => {
    const base = valid({ optionType: 'Date', options: ['2026-07-14', '2026-07-15'] })
    const lateEvening = new Date('2026-07-15T23:30:00Z')
    expect(validatePollForm(base, lateEvening, 'UTC').option).toBeUndefined()
    expect(validatePollForm(base, lateEvening, 'Pacific/Auckland').option).toEqual({ 0: 'polls.form.validation.datePast' })
  })

  it('requires a closing time in the future', () => {
    // 10:00 UTC is 12:00 in Brussels
    expect(validatePollForm(valid({ closesAt: '2026-07-15T12:01' }), now, zone).closesAt).toBeUndefined()
    expect(validatePollForm(valid({ closesAt: '2026-07-15T12:00' }), now, zone).closesAt).toBe('polls.form.validation.closesAtPast')
    expect(validatePollForm(valid({ closesAt: '2026-07-15T11:59' }), now, zone).closesAt).toBe('polls.form.validation.closesAtPast')
    expect(validatePollForm(valid({ closesAt: '2026-07-15T11:59' }), now, 'UTC').closesAt).toBeUndefined()
    expect(validatePollForm(valid({ closesAt: 'soon' }), now, zone).closesAt).toBe('polls.form.validation.closesAtInvalid')
  })
})

describe('request bodies', () => {
  it('builds a text poll body with trimmed values and a UTC closing time', () => {
    const body = buildPollBody({ ...defaultPollForm(), question: ' Where? ', description: ' Friday ', kind: 'Multiple', options: [' Pizza ', 'Sushi'], anonymous: true, allowAddOptions: true, closesAt: '2026-07-20T18:00' }, zone)
    expect(body).toEqual({
      question: 'Where?',
      description: 'Friday',
      kind: 'Multiple',
      optionType: 'Text',
      options: [{ text: 'Pizza' }, { text: 'Sushi' }],
      allowAddOptions: true,
      anonymous: true,
      closesAt: '2026-07-20T16:00:00.000Z',
    })
  })

  it('builds a date poll body and leaves out empty optionals', () => {
    const body = buildPollBody({ ...defaultPollForm(), question: 'Day?', optionType: 'Date', options: ['2026-08-01', '2026-08-02'] }, zone)
    expect(body).toEqual({ question: 'Day?', kind: 'Single', optionType: 'Date', options: [{ date: '2026-08-01' }, { date: '2026-08-02' }], allowAddOptions: false, anonymous: false })
  })

  it('builds an edit body that can clear the closing time', () => {
    expect(buildPollEditBody({ question: ' New ', description: '', closesAt: '', allowAddOptions: true }, zone)).toEqual({ question: 'New', closesAt: null, allowAddOptions: true })
    expect(buildPollEditBody({ question: 'N', description: 'd', closesAt: '2026-01-15T09:00', allowAddOptions: false }, zone)).toEqual({ question: 'N', description: 'd', closesAt: '2026-01-15T08:00:00.000Z', allowAddOptions: false })
  })

  it('converts the closing time both ways, also across daylight saving', () => {
    expect(closesAtToIso('', zone)).toBeNull()
    expect(closesAtToIso('2026-07-20T18:00', zone)).toBe('2026-07-20T16:00:00.000Z')
    expect(closesAtToIso('2026-01-20T18:00', zone)).toBe('2026-01-20T17:00:00.000Z')
    expect(closesAtToWall('2026-07-20T16:00:00Z', zone)).toBe('2026-07-20T18:00')
    expect(closesAtToWall(null, zone)).toBe('')
  })
})
