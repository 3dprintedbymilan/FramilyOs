import {
  defaultCurrency,
  evenBasisPoints,
  formatAmountInput,
  formatPercentInput,
  fullBasisPoints,
  isSupportedCurrency,
  maxAmountMinor,
  parseAmount,
  parsePercent,
  splitEqual,
  splitPercentage,
  validateExact,
} from './money'

export const splitTypes = ['Equal', 'Percentage', 'Exact'] as const
export type SplitType = (typeof splitTypes)[number]

export const maxDescriptionChars = 120
export const maxNoteChars = 200
export const minExpenseDate = '2000-01-01'
export const lastCurrencyKey = 'framily_last_currency'

export interface ExpenseAuthor {
  userId: string | null
  displayName: string
  hasAvatar: boolean
  isFormerMember: boolean
}

export interface ExpenseShare {
  user: ExpenseAuthor
  amountMinor: number
  percentBasisPoints: number | null
}

export interface Expense {
  id: string
  spaceId: string
  description: string
  amountMinor: number
  currency: string
  date: string
  paidBy: ExpenseAuthor
  splitType: SplitType
  shares: ExpenseShare[]
  createdBy: ExpenseAuthor
  createdAt: string
  updatedAt: string | null
  canManage: boolean
}

export interface Settlement {
  id: string
  spaceId: string
  from: ExpenseAuthor
  to: ExpenseAuthor
  amountMinor: number
  currency: string
  date: string
  note: string | null
  createdBy: ExpenseAuthor
  createdAt: string
  canManage: boolean
}

export interface Balance {
  user: ExpenseAuthor
  netMinor: number
}

export interface Transfer {
  from: ExpenseAuthor
  to: ExpenseAuthor
  amountMinor: number
}

export interface CurrencyBalances {
  currency: string
  balances: Balance[]
  settleUp: Transfer[]
}

export interface BalancesResponse {
  currencies: CurrencyBalances[]
  me: { currency: string, netMinor: number }[]
}

export interface ExpenseBody {
  description: string
  amountMinor: number
  currency: string
  date: string
  paidByUserId: string
  split: {
    type: SplitType
    participants: { userId: string, percentBasisPoints?: number, amountMinor?: number }[]
  }
}

export interface SettlementBody {
  fromUserId: string
  toUserId: string
  amountMinor: number
  currency: string
  date?: string
  note?: string
}

export interface SettlementPrefill {
  from?: string | null
  to?: string | null
  amountMinor?: number
  currency?: string
}

export interface PersonOption {
  userId: string
  displayName: string
}

// ---------------------------------------------------------------- display helpers

export function isFormer(author: Pick<ExpenseAuthor, 'userId' | 'isFormerMember'>): boolean {
  return author.isFormerMember || !author.userId
}

export function authorSameAs(author: Pick<ExpenseAuthor, 'userId'>, userId: string | null | undefined): boolean {
  return !!userId && author.userId === userId
}

export function dayLabel(date: string, locale: string): string {
  const parsed = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date)
  if (!parsed) return date
  const instant = Date.UTC(Number(parsed[1]), Number(parsed[2]) - 1, Number(parsed[3]))
  try {
    return new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeZone: 'UTC' }).format(instant)
  }
  catch {
    return date
  }
}

export function myShareOf(expense: Pick<Expense, 'shares'>, userId: string | null | undefined): number | null {
  if (!userId) return null
  const share = expense.shares.find((item) => item.user.userId === userId)
  return share ? share.amountMinor : null
}

export function hasFormerPeople(expense: Pick<Expense, 'paidBy' | 'shares'>): boolean {
  return isFormer(expense.paidBy) || expense.shares.some((share) => isFormer(share.user))
}

export type NetKind = 'owed' | 'owes' | 'settled'

export function netKind(netMinor: number): NetKind {
  return netMinor > 0 ? 'owed' : netMinor < 0 ? 'owes' : 'settled'
}

/** Debtors first (most negative first), then creditors; stable for equal nets. */
export function sortBalances(balances: readonly Balance[]): Balance[] {
  return balances
    .map((balance, index) => ({ balance, index }))
    .sort((a, b) => a.balance.netMinor - b.balance.netMinor || a.index - b.index)
    .map((item) => item.balance)
}

export function readLastCurrency(): string {
  try {
    const stored = window.localStorage.getItem(lastCurrencyKey)
    if (stored && isSupportedCurrency(stored)) return stored
  }
  catch {
    // storage unavailable: use the default
  }
  return defaultCurrency
}

export function rememberCurrency(currency: string) {
  try {
    window.localStorage.setItem(lastCurrencyKey, currency)
  }
  catch {
    // storage unavailable: nothing to remember
  }
}

// ---------------------------------------------------------------- expense form

export interface ExpenseFormState {
  description: string
  amount: string
  currency: string
  date: string
  paidBy: string
  splitType: SplitType
  participants: string[]
  percents: Record<string, string>
  exacts: Record<string, string>
}

export type ExpenseField = 'description' | 'amount' | 'currency' | 'date' | 'paidBy' | 'split'

export type ExpenseIssue =
  | 'descriptionRequired'
  | 'descriptionTooLong'
  | 'amountRequired'
  | 'amountInvalid'
  | 'amountRange'
  | 'dateInvalid'
  | 'dateRange'
  | 'currencyUnsupported'
  | 'paidByRequired'
  | 'participantsRequired'
  | 'percentInvalid'
  | 'percentSum'
  | 'exactInvalid'
  | 'exactSum'

export function defaultExpenseForm(memberIds: readonly string[], meId: string, currency: string, today: string): ExpenseFormState {
  return {
    description: '',
    amount: '',
    currency,
    date: today,
    paidBy: memberIds.includes(meId) ? meId : (memberIds[0] ?? ''),
    splitType: 'Equal',
    participants: [...memberIds],
    percents: {},
    exacts: {},
  }
}

export function expenseToForm(expense: Expense, locale: string, memberIds: readonly string[]): ExpenseFormState {
  const selected = new Set(expense.shares.map((share) => share.user.userId))
  const percents: Record<string, string> = {}
  const exacts: Record<string, string> = {}
  for (const share of expense.shares) {
    const userId = share.user.userId
    if (!userId) continue
    if (expense.splitType === 'Percentage' && share.percentBasisPoints !== null) percents[userId] = formatPercentInput(share.percentBasisPoints, locale)
    if (expense.splitType === 'Exact') exacts[userId] = formatAmountInput(share.amountMinor, expense.currency, locale)
  }
  return {
    description: expense.description,
    amount: formatAmountInput(expense.amountMinor, expense.currency, locale),
    currency: expense.currency,
    date: expense.date,
    paidBy: expense.paidBy.userId ?? '',
    splitType: expense.splitType,
    participants: memberIds.filter((id) => selected.has(id)),
    percents,
    exacts,
  }
}

export interface SplitPreview {
  total: number | null
  /** Per-person amounts in minor units; only filled when the algorithm can produce them. */
  shares: Record<string, number>
  complete: boolean
  /** Exact: minor units still to allocate (negative = over). Percentage: basis points still to allocate. */
  remaining: number | null
  inputsValid: boolean
}

export function parsedTotal(form: Pick<ExpenseFormState, 'amount' | 'currency'>, locale: string): number | null {
  const total = parseAmount(form.amount, locale, form.currency)
  return total !== null && total >= 1 && total <= maxAmountMinor ? total : null
}

/** What the person sees per participant; uses the same allocators as the server contract. */
export function computePreview(form: ExpenseFormState, locale: string): SplitPreview {
  const total = parsedTotal(form, locale)
  const empty: SplitPreview = { total, shares: {}, complete: false, remaining: null, inputsValid: true }
  const toRecord = (rows: readonly { userId: string, amountMinor: number }[]) => Object.fromEntries(rows.map((row) => [row.userId, row.amountMinor]))

  if (form.splitType === 'Equal') {
    if (total === null || !form.participants.length) return empty
    return { ...empty, shares: toRecord(splitEqual(total, form.participants)), complete: true }
  }

  if (form.splitType === 'Percentage') {
    let sum = 0
    let inputsValid = true
    const entries: { userId: string, basisPoints: number }[] = []
    for (const userId of form.participants) {
      const text = form.percents[userId] ?? ''
      const parsed = text.trim() ? parsePercent(text, locale) : 0
      if (parsed === null || parsed > fullBasisPoints) inputsValid = false
      else if (!text.trim() || parsed < 1) inputsValid = false
      const value = parsed === null ? 0 : parsed
      sum += value
      entries.push({ userId, basisPoints: value })
    }
    const remaining = form.participants.length ? fullBasisPoints - sum : null
    if (total === null || !inputsValid || remaining !== 0) return { ...empty, remaining, inputsValid }
    const shares = splitPercentage(total, entries)
    return shares ? { ...empty, shares: toRecord(shares), complete: true, remaining, inputsValid } : { ...empty, remaining, inputsValid }
  }

  let inputsValid = true
  const entries: { userId: string, amountMinor: number }[] = []
  for (const userId of form.participants) {
    const text = form.exacts[userId] ?? ''
    const parsed = text.trim() ? parseAmount(text, locale, form.currency) : 0
    if (parsed === null) inputsValid = false
    entries.push({ userId, amountMinor: parsed ?? 0 })
  }
  const checked = validateExact(total ?? 0, entries)
  const remaining = total === null ? null : checked.remaining
  return { total, shares: toRecord(entries), complete: inputsValid && total !== null && checked.valid, remaining, inputsValid }
}

function validDate(value: string): boolean {
  const parsed = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value)
  if (!parsed) return false
  const stamp = Date.UTC(Number(parsed[1]), Number(parsed[2]) - 1, Number(parsed[3]))
  return new Date(stamp).toISOString().slice(0, 10) === value
}

export function validateExpenseForm(form: ExpenseFormState, locale: string): Partial<Record<ExpenseField, ExpenseIssue>> {
  const issues: Partial<Record<ExpenseField, ExpenseIssue>> = {}
  const description = form.description.trim()
  if (!description) issues.description = 'descriptionRequired'
  else if (Array.from(description).length > maxDescriptionChars) issues.description = 'descriptionTooLong'

  if (!isSupportedCurrency(form.currency)) issues.currency = 'currencyUnsupported'

  if (!form.amount.trim()) issues.amount = 'amountRequired'
  else {
    const parsed = parseAmount(form.amount, locale, form.currency)
    if (parsed === null) issues.amount = 'amountInvalid'
    else if (parsed < 1 || parsed > maxAmountMinor) issues.amount = 'amountRange'
  }

  if (!validDate(form.date)) issues.date = 'dateInvalid'
  else if (form.date < minExpenseDate) issues.date = 'dateRange'

  if (!form.paidBy) issues.paidBy = 'paidByRequired'

  if (!form.participants.length) {
    issues.split = 'participantsRequired'
    return issues
  }

  const preview = computePreview(form, locale)
  if (form.splitType === 'Percentage') {
    if (!preview.inputsValid) issues.split = 'percentInvalid'
    else if (preview.remaining !== 0) issues.split = 'percentSum'
  }
  else if (form.splitType === 'Exact') {
    if (!preview.inputsValid) issues.split = 'exactInvalid'
    else if (preview.total !== null && !preview.complete) issues.split = 'exactSum'
  }
  return issues
}

/** Builds the request body; call only after validateExpenseForm returned no issues. */
export function buildExpenseBody(form: ExpenseFormState, locale: string): ExpenseBody {
  const participants = form.participants.map((userId) => {
    if (form.splitType === 'Percentage') return { userId, percentBasisPoints: parsePercent(form.percents[userId] ?? '', locale) ?? 0 }
    if (form.splitType === 'Exact') {
      const text = form.exacts[userId] ?? ''
      return { userId, amountMinor: text.trim() ? (parseAmount(text, locale, form.currency) ?? 0) : 0 }
    }
    return { userId }
  })
  return {
    description: form.description.trim(),
    amountMinor: parseAmount(form.amount, locale, form.currency) ?? 0,
    currency: form.currency,
    date: form.date,
    paidByUserId: form.paidBy,
    split: { type: form.splitType, participants },
  }
}

/** Fresh default inputs for a split type, used until the person edits a per-person field. */
export function defaultSplitInputs(form: ExpenseFormState, locale: string): { percents: Record<string, string>, exacts: Record<string, string> } {
  const percents: Record<string, string> = {}
  const exacts: Record<string, string> = {}
  for (const entry of evenBasisPoints(form.participants)) percents[entry.userId] = formatPercentInput(entry.basisPoints, locale)
  const total = parsedTotal(form, locale)
  if (total !== null && form.participants.length) {
    for (const share of splitEqual(total, form.participants)) exacts[share.userId] = formatAmountInput(share.amountMinor, form.currency, locale)
  }
  return { percents, exacts }
}

export const serverCodeFields: Record<string, ExpenseField> = {
  unsupported_currency: 'currency',
  percentages_must_sum_to_100: 'split',
  amounts_must_sum_to_total: 'split',
  invalid_participant: 'split',
}

/** Maps the server's validation field names (any casing, nested "split.x") to form fields. */
export function mapExpenseFields(fields: Record<string, string>): Partial<Record<ExpenseField, string>> {
  const result: Partial<Record<ExpenseField, string>> = {}
  for (const [name, message] of Object.entries(fields)) {
    const key = name.toLowerCase()
    let field: ExpenseField | null = null
    if (key === 'description') field = 'description'
    else if (key === 'amountminor' || key === 'amount') field = 'amount'
    else if (key === 'currency') field = 'currency'
    else if (key === 'date') field = 'date'
    else if (key === 'paidbyuserid' || key === 'paidby') field = 'paidBy'
    else if (key.startsWith('split')) field = 'split'
    if (field && !result[field]) result[field] = message
  }
  return result
}

// ---------------------------------------------------------------- settlement form

export interface SettlementFormState {
  from: string
  to: string
  amount: string
  currency: string
  date: string
  note: string
}

export type SettlementField = 'from' | 'to' | 'amount' | 'currency' | 'date' | 'note'
export type SettlementIssue = 'fromRequired' | 'toRequired' | 'samePerson' | 'amountRequired' | 'amountInvalid' | 'amountRange' | 'dateInvalid' | 'noteTooLong'

export function validateSettlementForm(form: SettlementFormState, locale: string): Partial<Record<SettlementField, SettlementIssue>> {
  const issues: Partial<Record<SettlementField, SettlementIssue>> = {}
  if (!form.from) issues.from = 'fromRequired'
  if (!form.to) issues.to = 'toRequired'
  else if (form.to === form.from) issues.to = 'samePerson'
  if (!form.amount.trim()) issues.amount = 'amountRequired'
  else {
    const parsed = parseAmount(form.amount, locale, form.currency)
    if (parsed === null) issues.amount = 'amountInvalid'
    else if (parsed < 1 || parsed > maxAmountMinor) issues.amount = 'amountRange'
  }
  if (form.date && !validDate(form.date)) issues.date = 'dateInvalid'
  if (Array.from(form.note).length > maxNoteChars) issues.note = 'noteTooLong'
  return issues
}

export function buildSettlementBody(form: SettlementFormState, locale: string): SettlementBody {
  const note = form.note.trim()
  return {
    fromUserId: form.from,
    toUserId: form.to,
    amountMinor: parseAmount(form.amount, locale, form.currency) ?? 0,
    currency: form.currency,
    ...(form.date ? { date: form.date } : {}),
    ...(note ? { note } : {}),
  }
}

export function mapSettlementFields(fields: Record<string, string>): Partial<Record<SettlementField, string>> {
  const names: Record<string, SettlementField> = {
    fromuserid: 'from', touserid: 'to', amountminor: 'amount', currency: 'currency', date: 'date', note: 'note',
  }
  const result: Partial<Record<SettlementField, string>> = {}
  for (const [name, message] of Object.entries(fields)) {
    const field = names[name.toLowerCase()]
    if (field && !result[field]) result[field] = message
  }
  return result
}
