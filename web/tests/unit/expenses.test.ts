import { describe, expect, it } from 'vitest'
import {
  buildExpenseBody,
  buildSettlementBody,
  computePreview,
  dayLabel,
  defaultExpenseForm,
  defaultSplitInputs,
  expenseToForm,
  hasFormerPeople,
  isFormer,
  mapExpenseFields,
  mapSettlementFields,
  myShareOf,
  netKind,
  sortBalances,
  validateExpenseForm,
  validateSettlementForm,
} from '../../app/utils/expenses'
import type { Expense, ExpenseAuthor, ExpenseFormState } from '../../app/utils/expenses'

const EN = 'en-GB'
const NL = 'nl-BE'
const me = '11111111-1111-1111-1111-111111111111'
const alex = '22222222-2222-2222-2222-222222222222'
const sam = '33333333-3333-3333-3333-333333333333'
const members = [me, alex, sam]

function form(patch: Partial<ExpenseFormState> = {}): ExpenseFormState {
  return { ...defaultExpenseForm(members, me, 'EUR', '2026-07-15'), description: 'Dinner', amount: '100.00', ...patch }
}

describe('defaultExpenseForm', () => {
  it('selects everyone and pays as me', () => {
    const state = defaultExpenseForm(members, me, 'JPY', '2026-07-15')
    expect(state.participants).toEqual(members)
    expect(state.paidBy).toBe(me)
    expect(state.currency).toBe('JPY')
    expect(state.splitType).toBe('Equal')
  })
})

describe('computePreview', () => {
  it('previews equal splits with the contract rounding', () => {
    const preview = computePreview(form(), EN)
    expect(preview.complete).toBe(true)
    expect(preview.shares).toEqual({ [me]: 3334, [alex]: 3333, [sam]: 3333 })
  })

  it('previews 0.01 split two ways and JPY', () => {
    expect(computePreview(form({ amount: '0.01', participants: [alex, me] }), EN).shares).toEqual({ [me]: 1, [alex]: 0 })
    expect(computePreview(form({ amount: '1000', currency: 'JPY' }), EN).shares).toEqual({ [me]: 334, [alex]: 333, [sam]: 333 })
  })

  it('has no shares for an invalid amount or nobody selected', () => {
    expect(computePreview(form({ amount: 'abc' }), EN).complete).toBe(false)
    expect(computePreview(form({ amount: '12.345' }), EN).total).toBeNull()
    expect(computePreview(form({ participants: [] }), EN).complete).toBe(false)
  })

  it('previews percentage splits only when they add up to 100%', () => {
    const base = { splitType: 'Percentage' as const, amount: '100,00', percents: { [me]: '33,33', [alex]: '33,33', [sam]: '33,34' } }
    const full = computePreview(form(base), NL)
    expect(full.remaining).toBe(0)
    expect(full.shares).toEqual({ [me]: 3333, [alex]: 3333, [sam]: 3334 })
    const partial = computePreview(form({ ...base, percents: { [me]: '50', [alex]: '25', [sam]: '' } }), NL)
    expect(partial.remaining).toBe(2500)
    expect(partial.complete).toBe(false)
    expect(partial.shares).toEqual({})
    const over = computePreview(form({ ...base, percents: { [me]: '60', [alex]: '30', [sam]: '20' } }), NL)
    expect(over.remaining).toBe(-1000)
    expect(over.complete).toBe(false)
  })

  it('flags unparsable percentages', () => {
    expect(computePreview(form({ splitType: 'Percentage', percents: { [me]: 'x', [alex]: '50', [sam]: '50' } }), EN).inputsValid).toBe(false)
    expect(computePreview(form({ splitType: 'Percentage', percents: { [me]: '0', [alex]: '50', [sam]: '50' } }), EN).inputsValid).toBe(false)
  })

  it('tracks remaining and overflow for exact splits', () => {
    const base = { splitType: 'Exact' as const, amount: '10.00' }
    const done = computePreview(form({ ...base, exacts: { [me]: '4.00', [alex]: '3.00', [sam]: '3.00' } }), EN)
    expect(done.complete).toBe(true)
    expect(done.remaining).toBe(0)
    const left = computePreview(form({ ...base, exacts: { [me]: '4.00', [alex]: '', [sam]: '' } }), EN)
    expect(left.remaining).toBe(600)
    expect(left.complete).toBe(false)
    const over = computePreview(form({ ...base, exacts: { [me]: '8.00', [alex]: '3.00', [sam]: '' } }), EN)
    expect(over.remaining).toBe(-100)
    expect(computePreview(form({ ...base, exacts: { [me]: 'zz' } }), EN).inputsValid).toBe(false)
  })
})

describe('defaultSplitInputs', () => {
  it('prefills even percentages and an equal exact split', () => {
    const inputs = defaultSplitInputs(form(), NL)
    expect(inputs.percents).toEqual({ [me]: '33,34', [alex]: '33,33', [sam]: '33,33' })
    expect(inputs.exacts).toEqual({ [me]: '33,34', [alex]: '33,33', [sam]: '33,33' })
  })

  it('leaves exact amounts empty without a valid total', () => {
    expect(defaultSplitInputs(form({ amount: '' }), EN).exacts).toEqual({})
  })
})

describe('validateExpenseForm', () => {
  it('accepts a valid form', () => {
    expect(validateExpenseForm(form(), EN)).toEqual({})
  })

  it('reports each field problem', () => {
    expect(validateExpenseForm(form({ description: '   ' }), EN).description).toBe('descriptionRequired')
    expect(validateExpenseForm(form({ description: 'x'.repeat(121) }), EN).description).toBe('descriptionTooLong')
    expect(validateExpenseForm(form({ amount: '' }), EN).amount).toBe('amountRequired')
    expect(validateExpenseForm(form({ amount: '1.234' }), EN).amount).toBe('amountInvalid')
    expect(validateExpenseForm(form({ amount: '0' }), EN).amount).toBe('amountRange')
    expect(validateExpenseForm(form({ amount: '10000000.01' }), EN).amount).toBe('amountRange')
    expect(validateExpenseForm(form({ amount: '10000000.00' }), EN).amount).toBeUndefined()
    expect(validateExpenseForm(form({ date: '2026-02-30' }), EN).date).toBe('dateInvalid')
    expect(validateExpenseForm(form({ date: '1999-12-31' }), EN).date).toBe('dateRange')
    expect(validateExpenseForm(form({ currency: 'XYZ' }), EN).currency).toBe('currencyUnsupported')
    expect(validateExpenseForm(form({ paidBy: '' }), EN).paidBy).toBe('paidByRequired')
    expect(validateExpenseForm(form({ participants: [] }), EN).split).toBe('participantsRequired')
  })

  it('checks percentage and exact sums', () => {
    expect(validateExpenseForm(form({ splitType: 'Percentage', percents: { [me]: '50', [alex]: '30', [sam]: '10' } }), EN).split).toBe('percentSum')
    expect(validateExpenseForm(form({ splitType: 'Percentage', percents: { [me]: '50', [alex]: 'x', [sam]: '50' } }), EN).split).toBe('percentInvalid')
    expect(validateExpenseForm(form({ splitType: 'Percentage', percents: { [me]: '50', [alex]: '25', [sam]: '25' } }), EN).split).toBeUndefined()
    expect(validateExpenseForm(form({ splitType: 'Exact', exacts: { [me]: '50', [alex]: '25', [sam]: '24' } }), EN).split).toBe('exactSum')
    expect(validateExpenseForm(form({ splitType: 'Exact', exacts: { [me]: '50', [alex]: '25', [sam]: '25' } }), EN).split).toBeUndefined()
    expect(validateExpenseForm(form({ splitType: 'Exact', exacts: { [me]: '50', [alex]: 'q', [sam]: '25' } }), EN).split).toBe('exactInvalid')
  })
})

describe('buildExpenseBody', () => {
  it('sends only user ids for equal splits', () => {
    expect(buildExpenseBody(form({ description: '  Dinner  ', amount: '1.234,50' }), EN)).toEqual({
      description: 'Dinner',
      amountMinor: 123450,
      currency: 'EUR',
      date: '2026-07-15',
      paidByUserId: me,
      split: { type: 'Equal', participants: [{ userId: me }, { userId: alex }, { userId: sam }] },
    })
  })

  it('sends basis points and exact amounts as integers', () => {
    const percent = buildExpenseBody(form({ splitType: 'Percentage', percents: { [me]: '33,33', [alex]: '33.33', [sam]: '33.34' } }), EN)
    expect(percent.split.participants).toEqual([
      { userId: me, percentBasisPoints: 3333 },
      { userId: alex, percentBasisPoints: 3333 },
      { userId: sam, percentBasisPoints: 3334 },
    ])
    const exact = buildExpenseBody(form({ splitType: 'Exact', exacts: { [me]: '50', [alex]: '', [sam]: '50.00' } }), EN)
    expect(exact.split.participants).toEqual([
      { userId: me, amountMinor: 5000 },
      { userId: alex, amountMinor: 0 },
      { userId: sam, amountMinor: 5000 },
    ])
  })

  it('matches the preview for random-looking inputs', () => {
    const state = form({ splitType: 'Percentage', amount: '0.07', percents: { [me]: '33.33', [alex]: '33.33', [sam]: '33.34' } })
    const preview = computePreview(state, EN)
    const total = Object.values(preview.shares).reduce((a, b) => a + b, 0)
    expect(total).toBe(7)
  })
})

describe('expenseToForm', () => {
  const author = (userId: string | null, displayName: string): ExpenseAuthor => ({ userId, displayName, hasAvatar: false, isFormerMember: userId === null })
  const expense: Expense = {
    id: 'e1',
    spaceId: 's1',
    description: 'Taxi',
    amountMinor: 1050,
    currency: 'EUR',
    date: '2026-07-01',
    paidBy: author(alex, 'Alex'),
    splitType: 'Percentage',
    shares: [
      { user: author(me, 'Jamie'), amountMinor: 525, percentBasisPoints: 5000 },
      { user: author(alex, 'Alex'), amountMinor: 525, percentBasisPoints: 5000 },
    ],
    createdBy: author(alex, 'Alex'),
    createdAt: '2026-07-01T10:00:00Z',
    updatedAt: null,
    canManage: true,
  }

  it('fills the form from a stored expense in the viewer locale', () => {
    const result = expenseToForm(expense, NL, members)
    expect(result.amount).toBe('10,50')
    expect(result.paidBy).toBe(alex)
    expect(result.participants).toEqual([me, alex])
    expect(result.percents).toEqual({ [me]: '50', [alex]: '50' })
    expect(validateExpenseForm(result, NL)).toEqual({})
  })

  it('round trips an exact expense', () => {
    const exact: Expense = { ...expense, splitType: 'Exact', shares: [{ user: author(me, 'Jamie'), amountMinor: 1000, percentBasisPoints: null }, { user: author(alex, 'Alex'), amountMinor: 50, percentBasisPoints: null }] }
    const result = expenseToForm(exact, EN, members)
    expect(result.exacts).toEqual({ [me]: '10.00', [alex]: '0.50' })
    expect(buildExpenseBody(result, EN).split.participants).toEqual([{ userId: me, amountMinor: 1000 }, { userId: alex, amountMinor: 50 }])
  })

  it('finds my share and former people', () => {
    expect(myShareOf(expense, me)).toBe(525)
    expect(myShareOf(expense, sam)).toBeNull()
    expect(myShareOf(expense, null)).toBeNull()
    expect(hasFormerPeople(expense)).toBe(false)
    expect(hasFormerPeople({ ...expense, shares: [{ user: author(null, 'Former member'), amountMinor: 1, percentBasisPoints: null }] })).toBe(true)
    expect(isFormer(author(null, 'x'))).toBe(true)
  })
})

describe('server error mapping', () => {
  it('maps validation fields to form fields', () => {
    expect(mapExpenseFields({ description: 'a', amountMinor: 'b', currency: 'c', date: 'd', paidByUserId: 'e', 'split.Participants': 'f' })).toEqual({
      description: 'a', amount: 'b', currency: 'c', date: 'd', paidBy: 'e', split: 'f',
    })
    expect(mapExpenseFields({ unknown: 'x' })).toEqual({})
    expect(mapSettlementFields({ fromUserId: 'a', toUserId: 'b', amountMinor: 'c', note: 'n', date: 'd', currency: 'x' })).toEqual({
      from: 'a', to: 'b', amount: 'c', note: 'n', date: 'd', currency: 'x',
    })
  })
})

describe('balances helpers', () => {
  it('classifies nets', () => {
    expect(netKind(5)).toBe('owed')
    expect(netKind(-5)).toBe('owes')
    expect(netKind(0)).toBe('settled')
  })

  it('sorts debtors first and keeps ties stable', () => {
    const user = (name: string): ExpenseAuthor => ({ userId: name, displayName: name, hasAvatar: false, isFormerMember: false })
    const sorted = sortBalances([
      { user: user('a'), netMinor: 0 },
      { user: user('b'), netMinor: 500 },
      { user: user('c'), netMinor: -700 },
      { user: user('d'), netMinor: 0 },
    ])
    expect(sorted.map((row) => row.user.userId)).toEqual(['c', 'a', 'd', 'b'])
  })
})

describe('settlement form', () => {
  const state = { from: me, to: alex, amount: '12,50', currency: 'EUR', date: '2026-07-15', note: '  cash  ' }

  it('validates and builds the body', () => {
    expect(validateSettlementForm(state, NL)).toEqual({})
    expect(buildSettlementBody(state, NL)).toEqual({ fromUserId: me, toUserId: alex, amountMinor: 1250, currency: 'EUR', date: '2026-07-15', note: 'cash' })
    expect(buildSettlementBody({ ...state, note: '', date: '' }, NL)).toEqual({ fromUserId: me, toUserId: alex, amountMinor: 1250, currency: 'EUR' })
  })

  it('reports problems', () => {
    expect(validateSettlementForm({ ...state, to: me }, NL).to).toBe('samePerson')
    expect(validateSettlementForm({ ...state, from: '' }, NL).from).toBe('fromRequired')
    expect(validateSettlementForm({ ...state, amount: '' }, NL).amount).toBe('amountRequired')
    expect(validateSettlementForm({ ...state, amount: '1,234' }, NL).amount).toBe('amountInvalid')
    expect(validateSettlementForm({ ...state, amount: '0' }, NL).amount).toBe('amountRange')
    expect(validateSettlementForm({ ...state, note: 'x'.repeat(201) }, NL).note).toBe('noteTooLong')
    expect(validateSettlementForm({ ...state, date: 'yesterday' }, NL).date).toBe('dateInvalid')
  })
})

describe('dayLabel', () => {
  it('formats calendar days without timezone shifts', () => {
    expect(dayLabel('2026-07-15', 'en-GB')).toBe('15 Jul 2026')
    expect(dayLabel('2026-07-15', 'nl-BE')).toContain('15')
    expect(dayLabel('garbage', 'en-GB')).toBe('garbage')
  })
})
