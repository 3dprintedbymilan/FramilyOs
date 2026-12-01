export const currencyExponents = {
  EUR: 2,
  USD: 2,
  GBP: 2,
  CHF: 2,
  SEK: 2,
  NOK: 2,
  DKK: 2,
  PLN: 2,
  CZK: 2,
  CAD: 2,
  AUD: 2,
  JPY: 0,
} as const

export type CurrencyCode = keyof typeof currencyExponents

export const currencyCodes = Object.keys(currencyExponents) as CurrencyCode[]
export const defaultCurrency: CurrencyCode = 'EUR'
export const maxAmountMinor = 1_000_000_000
export const percentExponent = 2
export const fullBasisPoints = 10_000

export function isSupportedCurrency(code: string): code is CurrencyCode {
  return Object.prototype.hasOwnProperty.call(currencyExponents, code)
}

/** Minor-unit exponent of a currency; unknown codes fall back to 2 so display never throws. */
export function currencyExponent(code: string): number {
  return isSupportedCurrency(code) ? currencyExponents[code] : 2
}

export interface Allocation {
  userId: string
  amountMinor: number
}

export interface PercentEntry {
  userId: string
  basisPoints: number
}

function compareIds(a: string, b: string): number {
  const left = a.toLowerCase()
  const right = b.toLowerCase()
  return left < right ? -1 : left > right ? 1 : 0
}

// ---------------------------------------------------------------- locale separators

export interface Separators {
  decimal: '.' | ','
}

export function separatorsFor(locale: string): Separators {
  try {
    const part = new Intl.NumberFormat(locale).formatToParts(1.5).find((item) => item.type === 'decimal')
    return { decimal: part?.value === ',' ? ',' : '.' }
  }
  catch {
    return { decimal: '.' }
  }
}

// ---------------------------------------------------------------- parsing

const maxInputLength = 24

function digitCount(text: string, char: string): number {
  let count = 0
  for (const item of text) if (item === char) count += 1
  return count
}

/**
 * Parses a decimal typed by a person into an integer scaled by 10^exponent, using integer string handling only.
 * Accepts "," and "." as decimal separator (the locale decides when it is ambiguous) and thousands separators.
 * Returns null for anything that is not a plain non-negative number or has more decimals than the exponent allows.
 */
export function parseDecimal(input: string, locale: string, exponent: number): number | null {
  const text = input.replace(/[\s  '’]/g, '')
  if (!text || text.length > maxInputLength || !/^[0-9.,]+$/.test(text)) return null
  const { decimal } = separatorsFor(locale)

  const dots = digitCount(text, '.')
  const commas = digitCount(text, ',')
  let group: string | null = null
  let whole = text
  let fraction = ''

  if (dots && commas) {
    const decimalChar = text.lastIndexOf('.') > text.lastIndexOf(',') ? '.' : ','
    group = decimalChar === '.' ? ',' : '.'
    if (digitCount(text, decimalChar) !== 1) return null
    const at = text.indexOf(decimalChar)
    whole = text.slice(0, at)
    fraction = text.slice(at + 1)
    if (fraction.includes(group)) return null
  }
  else if (dots || commas) {
    const sep = dots ? '.' : ','
    if (dots + commas > 1) {
      group = sep
    }
    else {
      const at = text.indexOf(sep)
      const head = text.slice(0, at)
      const tail = text.slice(at + 1)
      const asGroup = sep !== decimal && tail.length === 3 && head.length >= 1 && head.length <= 3 && !head.startsWith('0')
      if (asGroup) {
        group = sep
      }
      else {
        whole = head
        fraction = tail
      }
    }
  }

  if (group) {
    const escaped = group === '.' ? '\\.' : ','
    if (!new RegExp(`^\\d{1,3}(?:${escaped}\\d{3})+$`).test(whole)) return null
    whole = whole.split(group).join('')
  }

  if (!whole && !fraction) return null
  if (fraction.length > exponent) return null
  const scaled = BigInt(`${whole || '0'}${fraction.padEnd(exponent, '0')}`)
  if (scaled > BigInt(Number.MAX_SAFE_INTEGER)) return null
  return Number(scaled)
}

/** Parses an amount typed in the viewer's locale to minor units of the currency, or null when invalid. */
export function parseAmount(input: string, locale: string, currency: string): number | null {
  if (!isSupportedCurrency(currency)) return null
  return parseDecimal(input, locale, currencyExponents[currency])
}

/** Parses a percentage (max 2 decimals) to basis points, or null when invalid. */
export function parsePercent(input: string, locale: string): number | null {
  return parseDecimal(input.replace('%', ''), locale, percentExponent)
}

// ---------------------------------------------------------------- formatting

/** Exact decimal string ("-12.34") for a scaled integer, built with BigInt so large values never drift. */
export function toDecimalString(value: number, exponent: number): string {
  if (!Number.isFinite(value)) return ''
  const scaled = BigInt(Math.trunc(value))
  const negative = scaled < 0n
  const absolute = negative ? -scaled : scaled
  const scale = 10n ** BigInt(exponent)
  const whole = absolute / scale
  const rest = absolute % scale
  const fraction = exponent > 0 ? `.${rest.toString().padStart(exponent, '0')}` : ''
  return `${negative ? '-' : ''}${whole}${fraction}`
}

export function formatMoney(minor: number, currency: string, locale: string): string {
  const exponent = currencyExponent(currency)
  const decimal = toDecimalString(minor, exponent)
  if (!decimal) return ''
  try {
    const formatter = new Intl.NumberFormat(locale, { style: 'currency', currency })
    // Intl formats a decimal string exactly (no binary float round trip).
    return formatter.format(decimal as unknown as number)
  }
  catch {
    return `${decimal} ${currency}`
  }
}

/** Plain, ungrouped text for an input field, with the locale's decimal separator. */
export function formatScaledInput(value: number, exponent: number, locale: string, trimZeros = false): string {
  const decimal = toDecimalString(value, exponent)
  if (!decimal) return ''
  let [whole = '0', fraction = ''] = decimal.split('.')
  if (trimZeros) fraction = fraction.replace(/0+$/, '')
  return fraction ? `${whole}${separatorsFor(locale).decimal}${fraction}` : whole
}

export function formatAmountInput(minor: number, currency: string, locale: string): string {
  return formatScaledInput(minor, currencyExponent(currency), locale)
}

export function formatPercentInput(basisPoints: number, locale: string): string {
  return formatScaledInput(basisPoints, percentExponent, locale, true)
}

export function formatPercent(basisPoints: number, locale: string): string {
  return `${formatPercentInput(basisPoints, locale)}%`
}

// ---------------------------------------------------------------- split allocators (exactly the server contract)

/** Equal: participants sorted by userId; the first (total mod n) get one extra minor unit. */
export function splitEqual(total: number, userIds: readonly string[]): Allocation[] {
  const sorted = [...userIds].sort(compareIds)
  const count = sorted.length
  if (!count) return []
  const base = (total - (total % count)) / count
  const extra = total - base * count
  return sorted.map((userId, index) => ({ userId, amountMinor: index < extra ? base + 1 : base }))
}

/**
 * Percentage: floor of total*bp/10000, leftover minor units go one each to the largest remainders
 * (integer comparison of (total*bp) mod 10000), ties by userId order. Null unless the basis points are 1..10000 and sum to 10000.
 */
export function splitPercentage(total: number, entries: readonly PercentEntry[]): Allocation[] | null {
  if (!entries.length) return null
  let sum = 0
  for (const entry of entries) {
    if (!Number.isInteger(entry.basisPoints) || entry.basisPoints < 1 || entry.basisPoints > fullBasisPoints) return null
    sum += entry.basisPoints
  }
  if (sum !== fullBasisPoints) return null
  const sorted = [...entries].sort((a, b) => compareIds(a.userId, b.userId))
  const rows = sorted.map((entry) => {
    const product = total * entry.basisPoints
    const remainder = product % fullBasisPoints
    return { userId: entry.userId, floor: (product - remainder) / fullBasisPoints, remainder }
  })
  const leftover = total - rows.reduce((acc, row) => acc + row.floor, 0)
  const order = rows
    .map((row, index) => ({ index, remainder: row.remainder }))
    .sort((a, b) => b.remainder - a.remainder || a.index - b.index)
  const bonus = new Set(order.slice(0, leftover).map((item) => item.index))
  return rows.map((row, index) => ({ userId: row.userId, amountMinor: row.floor + (bonus.has(index) ? 1 : 0) }))
}

export interface ExactCheck {
  valid: boolean
  sum: number
  /** total - sum: positive while amounts are still to be allocated, negative when over-allocated. */
  remaining: number
  shares: Allocation[]
}

/** Exact: every amount >= 0, at least one > 0, and the sum must equal the total. Shares are returned in userId order. */
export function validateExact(total: number, entries: readonly Allocation[]): ExactCheck {
  const shares = [...entries].sort((a, b) => compareIds(a.userId, b.userId))
  let sum = 0
  let allValid = shares.length > 0
  let anyPositive = false
  for (const share of shares) {
    if (!Number.isInteger(share.amountMinor) || share.amountMinor < 0) allValid = false
    if (share.amountMinor > 0) anyPositive = true
    sum += share.amountMinor
  }
  return { valid: allValid && anyPositive && sum === total, sum, remaining: total - sum, shares }
}

/** Basis points for an even percentage split, remainders to the first participants by userId. */
export function evenBasisPoints(userIds: readonly string[]): PercentEntry[] {
  return splitEqual(fullBasisPoints, userIds).map((share) => ({ userId: share.userId, basisPoints: share.amountMinor }))
}
