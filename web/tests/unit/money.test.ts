import { describe, expect, it } from 'vitest'
import {
  currencyCodes,
  currencyExponent,
  currencyExponents,
  evenBasisPoints,
  formatAmountInput,
  formatMoney,
  formatPercent,
  formatPercentInput,
  isSupportedCurrency,
  parseAmount,
  parsePercent,
  separatorsFor,
  splitEqual,
  splitPercentage,
  toDecimalString,
  validateExact,
} from '../../app/utils/money'

const EN = 'en-GB'
const NL = 'nl-BE'

function digits(text: string): string {
  return text.replace(/\D/g, '')
}

describe('currency table', () => {
  it('lists exactly the supported currencies with their exponents', () => {
    expect(currencyCodes).toEqual(['EUR', 'USD', 'GBP', 'CHF', 'SEK', 'NOK', 'DKK', 'PLN', 'CZK', 'CAD', 'AUD', 'JPY'])
    for (const code of currencyCodes) expect(currencyExponents[code]).toBe(code === 'JPY' ? 0 : 2)
  })

  it('recognises supported codes only', () => {
    expect(isSupportedCurrency('EUR')).toBe(true)
    expect(isSupportedCurrency('JPY')).toBe(true)
    expect(isSupportedCurrency('eur')).toBe(false)
    expect(isSupportedCurrency('XYZ')).toBe(false)
    expect(isSupportedCurrency('toString')).toBe(false)
    expect(isSupportedCurrency('')).toBe(false)
  })

  it('falls back to two decimals for unknown codes', () => {
    expect(currencyExponent('JPY')).toBe(0)
    expect(currencyExponent('XYZ')).toBe(2)
  })

  it('knows the decimal separator per locale', () => {
    expect(separatorsFor(EN).decimal).toBe('.')
    expect(separatorsFor(NL).decimal).toBe(',')
    expect(separatorsFor('not a locale!!').decimal).toBe('.')
  })
})

describe('parseAmount', () => {
  const cases: [string, string, string, number | null][] = [
    // plain numbers
    [EN, 'EUR', '12', 1200],
    [EN, 'EUR', '0', 0],
    [EN, 'EUR', '0.05', 5],
    [EN, 'EUR', '12.3', 1230],
    [EN, 'EUR', '12.34', 1234],
    [EN, 'EUR', '007.50', 750],
    [EN, 'EUR', '.5', 50],
    [EN, 'EUR', '5.', 500],
    [EN, 'EUR', '  12.34  ', 1234],
    // both separators accepted regardless of locale
    [EN, 'EUR', '12,34', 1234],
    [EN, 'EUR', '12,5', 1250],
    [NL, 'EUR', '12,34', 1234],
    [NL, 'EUR', '12.34', 1234],
    [NL, 'EUR', '12.5', 1250],
    // thousands separators
    [EN, 'EUR', '1,234', 123400],
    [EN, 'EUR', '1,234.56', 123456],
    [EN, 'EUR', '1.234,56', 123456],
    [EN, 'EUR', '1,234,567.89', 123456789],
    [NL, 'EUR', '1.234', 123400],
    [NL, 'EUR', '1.234,56', 123456],
    [NL, 'EUR', '1,234.56', 123456],
    [NL, 'EUR', '1.234.567', 123456700],
    [EN, 'EUR', '1 234,56', 123456],
    [EN, 'EUR', '1 234.56', 123456],
    [EN, 'EUR', '1 234,56', 123456],
    [EN, 'EUR', "1'234.56", 123456],
    // boundaries
    [EN, 'EUR', '10000000.00', 1_000_000_000],
    [EN, 'EUR', '10000000.01', 1_000_000_001],
    [EN, 'EUR', '90071992547409.91', 9_007_199_254_740_991],
    // zero-exponent currency
    [EN, 'JPY', '1234', 1234],
    [EN, 'JPY', '1,234', 1234],
    [NL, 'JPY', '1.234', 1234],
    [EN, 'JPY', '1,234,567', 1234567],
    // too many decimals
    [EN, 'EUR', '12.345', null],
    [EN, 'EUR', '12,345.6', 1234560],
    [NL, 'EUR', '12,345', null],
    [EN, 'EUR', '0,001', null],
    [EN, 'JPY', '12.5', null],
    [EN, 'JPY', '12,5', null],
    [NL, 'JPY', '12,5', null],
    // malformed
    [EN, 'EUR', '', null],
    [EN, 'EUR', '   ', null],
    [EN, 'EUR', '.', null],
    [EN, 'EUR', ',', null],
    [EN, 'EUR', 'abc', null],
    [EN, 'EUR', '12a', null],
    [EN, 'EUR', '€12', null],
    [EN, 'EUR', '-5', null],
    [EN, 'EUR', '+5', null],
    [EN, 'EUR', '1e3', null],
    [EN, 'EUR', '1.2.3', null],
    [EN, 'EUR', '1,23,456', null],
    [EN, 'EUR', '1,2345,678', null],
    [EN, 'EUR', '1.234,567,8', null],
    [EN, 'EUR', '1,234,5', null],
    [EN, 'EUR', '12..5', null],
    [EN, 'EUR', '1,,5', null],
    [EN, 'EUR', '1.000.00', null],
    // too large for safe integers
    [EN, 'EUR', '90071992547409.92', null],
    [EN, 'EUR', '9007199254740993', null],
    [EN, 'EUR', '1'.repeat(30), null],
    // unsupported currency
    [EN, 'XYZ', '1', null],
    [EN, 'eur', '1', null],
  ]

  for (const [locale, currency, input, expected] of cases) {
    it(`${locale} ${currency} "${input}" -> ${expected}`, () => {
      expect(parseAmount(input, locale, currency)).toBe(expected)
    })
  }

  it('never loses precision for amounts that floats cannot hold', () => {
    expect(parseAmount('0.29', EN, 'EUR')).toBe(29)
    expect(parseAmount('1.15', EN, 'EUR')).toBe(115)
    expect(parseAmount('4.35', EN, 'EUR')).toBe(435)
    expect(parseAmount('8.20', EN, 'EUR')).toBe(820)
  })
})

describe('parsePercent', () => {
  it('parses to basis points with at most two decimals', () => {
    expect(parsePercent('50', EN)).toBe(5000)
    expect(parsePercent('33.33', EN)).toBe(3333)
    expect(parsePercent('33,33', NL)).toBe(3333)
    expect(parsePercent('12,5', EN)).toBe(1250)
    expect(parsePercent('100 %', EN)).toBe(10000)
    expect(parsePercent('0.01', EN)).toBe(1)
    expect(parsePercent('33.333', EN)).toBeNull()
    expect(parsePercent('abc', EN)).toBeNull()
    expect(parsePercent('', EN)).toBeNull()
  })
})

describe('formatting', () => {
  it('builds exact decimal strings', () => {
    expect(toDecimalString(1234, 2)).toBe('12.34')
    expect(toDecimalString(5, 2)).toBe('0.05')
    expect(toDecimalString(0, 2)).toBe('0.00')
    expect(toDecimalString(-5, 2)).toBe('-0.05')
    expect(toDecimalString(-1234, 2)).toBe('-12.34')
    expect(toDecimalString(1234, 0)).toBe('1234')
    expect(toDecimalString(Number.NaN, 2)).toBe('')
    expect(toDecimalString(9_007_199_254_740_991, 2)).toBe('90071992547409.91')
  })

  it('formats currency per locale', () => {
    expect(formatMoney(1234, 'EUR', EN)).toBe('€12.34')
    expect(formatMoney(0, 'EUR', EN)).toBe('€0.00')
    expect(formatMoney(5, 'EUR', EN)).toBe('€0.05')
    expect(formatMoney(-5, 'EUR', EN)).toMatch(/^-€0\.05$/)
    expect(formatMoney(123456, 'EUR', EN)).toBe('€1,234.56')
    expect(formatMoney(1234, 'EUR', NL).replace(/\s/g, ' ')).toBe('€ 12,34')
    expect(formatMoney(123456, 'EUR', NL).replace(/\s/g, ' ')).toBe('€ 1.234,56')
    expect(digits(formatMoney(1500, 'JPY', EN))).toBe('1500')
    expect(formatMoney(1500, 'JPY', EN)).toContain('1,500')
    expect(formatMoney(1234, 'USD', EN)).toBe('US$12.34')
  })

  it('keeps every digit for huge values (no float drift)', () => {
    expect(digits(formatMoney(9_007_199_254_740_991, 'EUR', EN))).toBe('9007199254740991')
    expect(digits(formatMoney(1_000_000_001, 'EUR', EN))).toBe('1000000001')
    expect(digits(formatMoney(9_007_199_254_740_991, 'JPY', NL))).toBe('9007199254740991')
    expect(digits(formatMoney(-9_007_199_254_740_991, 'EUR', EN))).toBe('9007199254740991')
  })

  it('does not throw for unknown currencies or invalid numbers', () => {
    expect(formatMoney(1234, 'XYZ', EN)).toContain('12.34')
    expect(formatMoney(Number.NaN, 'EUR', EN)).toBe('')
  })

  it('writes input text with the locale decimal separator', () => {
    expect(formatAmountInput(1234, 'EUR', EN)).toBe('12.34')
    expect(formatAmountInput(1234, 'EUR', NL)).toBe('12,34')
    expect(formatAmountInput(1200, 'EUR', NL)).toBe('12,00')
    expect(formatAmountInput(1234, 'JPY', NL)).toBe('1234')
    expect(formatPercentInput(3333, NL)).toBe('33,33')
    expect(formatPercentInput(5000, EN)).toBe('50')
    expect(formatPercentInput(1250, EN)).toBe('12.5')
    expect(formatPercent(1250, NL)).toBe('12,5%')
  })

  it('round trips minor units through input text in both locales', () => {
    const values = [0, 1, 9, 10, 99, 100, 101, 1234, 99999, 100000, 123456789, 1_000_000_000, 9_007_199_254_740_991]
    for (const locale of [EN, NL]) {
      for (const value of values) {
        expect(parseAmount(formatAmountInput(value, 'EUR', locale), locale, 'EUR')).toBe(value)
        expect(parseAmount(formatAmountInput(value, 'JPY', locale), locale, 'JPY')).toBe(value)
      }
    }
  })
})

const idA = '11111111-1111-1111-1111-111111111111'
const idB = '22222222-2222-2222-2222-222222222222'
const idC = '33333333-3333-3333-3333-333333333333'

describe('splitEqual', () => {
  it('splits 100.00 three ways, extra cent to the first by id', () => {
    expect(splitEqual(10000, [idC, idA, idB])).toEqual([
      { userId: idA, amountMinor: 3334 },
      { userId: idB, amountMinor: 3333 },
      { userId: idC, amountMinor: 3333 },
    ])
  })

  it('splits 0.01 two ways', () => {
    expect(splitEqual(1, [idB, idA])).toEqual([
      { userId: idA, amountMinor: 1 },
      { userId: idB, amountMinor: 0 },
    ])
  })

  it('handles one participant, exact division and totals below the head count', () => {
    expect(splitEqual(777, [idA])).toEqual([{ userId: idA, amountMinor: 777 }])
    expect(splitEqual(900, [idA, idB, idC]).map((s) => s.amountMinor)).toEqual([300, 300, 300])
    expect(splitEqual(2, [idA, idB, idC]).map((s) => s.amountMinor)).toEqual([1, 1, 0])
    expect(splitEqual(1000, [])).toEqual([])
  })

  it('splits JPY whole units', () => {
    expect(splitEqual(1000, [idA, idB, idC]).map((s) => s.amountMinor)).toEqual([334, 333, 333])
  })

  it('sorts case-insensitively by userId', () => {
    const upper = 'AAAAAAAA-0000-0000-0000-000000000000'
    expect(splitEqual(3, ['bbbbbbbb-0000-0000-0000-000000000000', upper])[0]!.userId).toBe(upper)
  })

  it('does not mutate its input', () => {
    const ids = [idC, idA, idB]
    splitEqual(10, ids)
    expect(ids).toEqual([idC, idA, idB])
  })
})

describe('splitPercentage', () => {
  it('gives leftover cents to the largest remainders', () => {
    // 100.00 split 33.33 / 33.33 / 33.34
    const result = splitPercentage(10000, [
      { userId: idA, basisPoints: 3333 },
      { userId: idB, basisPoints: 3333 },
      { userId: idC, basisPoints: 3334 },
    ])
    expect(result).toEqual([
      { userId: idA, amountMinor: 3333 },
      { userId: idB, amountMinor: 3333 },
      { userId: idC, amountMinor: 3334 },
    ])
  })

  it('breaks remainder ties by userId order', () => {
    // 0.01 split 50/50: both remainders equal 5000, the first by id gets the cent
    expect(splitPercentage(1, [{ userId: idB, basisPoints: 5000 }, { userId: idA, basisPoints: 5000 }])).toEqual([
      { userId: idA, amountMinor: 1 },
      { userId: idB, amountMinor: 0 },
    ])
    // 0.02 split thirds: remainders 6666/6666/6667 -> the largest remainder first, then id order
    const thirds = splitPercentage(2, [
      { userId: idA, basisPoints: 3333 },
      { userId: idB, basisPoints: 3333 },
      { userId: idC, basisPoints: 3334 },
    ])!
    expect(thirds.map((s) => s.amountMinor)).toEqual([1, 0, 1])
  })

  it('prefers the larger fractional remainder over id order', () => {
    // total 10: 70% = 7 exactly, 25% = 2.5, 5% = 0.5 -> floors 7,2,0 leftover 1 -> tie 5000/5000 goes to the first by id
    expect(splitPercentage(10, [
      { userId: idA, basisPoints: 7000 },
      { userId: idB, basisPoints: 2500 },
      { userId: idC, basisPoints: 500 },
    ])!.map((s) => s.amountMinor)).toEqual([7, 3, 0])
    // total 3: 33.34% = 1.0002, 33.33% = 0.9999 and 33.33% = 0.9999 -> leftover 1 goes to a 0.9999 remainder (first by id)
    expect(splitPercentage(3, [
      { userId: idA, basisPoints: 3334 },
      { userId: idB, basisPoints: 3333 },
      { userId: idC, basisPoints: 3333 },
    ])!.map((s) => s.amountMinor)).toEqual([1, 1, 1])
  })

  it('handles 100 percent for one person and JPY amounts', () => {
    expect(splitPercentage(12345, [{ userId: idA, basisPoints: 10000 }])).toEqual([{ userId: idA, amountMinor: 12345 }])
    expect(splitPercentage(1000, [{ userId: idA, basisPoints: 3333 }, { userId: idB, basisPoints: 6667 }])!.map((s) => s.amountMinor)).toEqual([333, 667])
  })

  it('is null unless basis points are valid and sum to 10000', () => {
    expect(splitPercentage(100, [{ userId: idA, basisPoints: 5000 }, { userId: idB, basisPoints: 4999 }])).toBeNull()
    expect(splitPercentage(100, [{ userId: idA, basisPoints: 5001 }, { userId: idB, basisPoints: 5000 }])).toBeNull()
    expect(splitPercentage(100, [{ userId: idA, basisPoints: 0 }, { userId: idB, basisPoints: 10000 }])).toBeNull()
    expect(splitPercentage(100, [{ userId: idA, basisPoints: 10001 }])).toBeNull()
    expect(splitPercentage(100, [{ userId: idA, basisPoints: 50.5 }, { userId: idB, basisPoints: 9949.5 }])).toBeNull()
    expect(splitPercentage(100, [])).toBeNull()
  })
})

describe('validateExact', () => {
  it('accepts amounts that add up to the total', () => {
    const result = validateExact(1000, [{ userId: idB, amountMinor: 400 }, { userId: idA, amountMinor: 600 }])
    expect(result.valid).toBe(true)
    expect(result.remaining).toBe(0)
    expect(result.sum).toBe(1000)
    expect(result.shares.map((s) => s.userId)).toEqual([idA, idB])
  })

  it('allows zero amounts when at least one is positive', () => {
    expect(validateExact(500, [{ userId: idA, amountMinor: 500 }, { userId: idB, amountMinor: 0 }]).valid).toBe(true)
  })

  it('reports remaining and overflow', () => {
    expect(validateExact(1000, [{ userId: idA, amountMinor: 300 }]).remaining).toBe(700)
    expect(validateExact(1000, [{ userId: idA, amountMinor: 1200 }]).remaining).toBe(-200)
    expect(validateExact(1000, [{ userId: idA, amountMinor: 300 }]).valid).toBe(false)
    expect(validateExact(1000, [{ userId: idA, amountMinor: 1200 }]).valid).toBe(false)
  })

  it('rejects negatives, fractions, empties and all zero', () => {
    expect(validateExact(0, [{ userId: idA, amountMinor: 0 }]).valid).toBe(false)
    expect(validateExact(1000, [{ userId: idA, amountMinor: 1100 }, { userId: idB, amountMinor: -100 }]).valid).toBe(false)
    expect(validateExact(1000, [{ userId: idA, amountMinor: 999.5 }, { userId: idB, amountMinor: 0.5 }]).valid).toBe(false)
    expect(validateExact(1000, []).valid).toBe(false)
  })
})

describe('evenBasisPoints', () => {
  it('always adds up to 10000', () => {
    for (let n = 1; n <= 12; n += 1) {
      const ids = Array.from({ length: n }, (_, i) => `00000000-0000-0000-0000-${String(i).padStart(12, '0')}`)
      expect(evenBasisPoints(ids).reduce((sum, e) => sum + e.basisPoints, 0)).toBe(10000)
    }
    expect(evenBasisPoints([idA, idB, idC]).map((e) => e.basisPoints)).toEqual([3334, 3333, 3333])
  })
})

// ------------------------------------------------------------------ property tests against an independent reference

function mulberry32(seed: number) {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

function guid(random: () => number): string {
  const hex = () => Math.floor(random() * 16).toString(16)
  const block = (n: number) => Array.from({ length: n }, hex).join('')
  return `${block(8)}-${block(4)}-${block(4)}-${block(4)}-${block(12)}`
}

/** Reference: rational arithmetic with BigInt, leftover units handed out one by one to the current best candidate. */
function referenceEqual(total: number, ids: string[]): Record<string, number> {
  const order = [...ids].sort()
  const out: Record<string, number> = {}
  const big = BigInt(total)
  const n = BigInt(order.length)
  for (let i = 0; i < order.length; i += 1) {
    out[order[i]!] = Number(big / n) + (BigInt(i) < big % n ? 1 : 0)
  }
  return out
}

function referencePercentage(total: number, entries: { id: string, bp: number }[]): Record<string, number> {
  const order = [...entries].sort((x, y) => (x.id < y.id ? -1 : 1))
  const state = order.map((e) => {
    const product = BigInt(total) * BigInt(e.bp)
    return { id: e.id, floor: product / 10000n, remainder: product % 10000n, bonus: 0n }
  })
  let given = state.reduce((acc, s) => acc + s.floor, 0n)
  while (given < BigInt(total)) {
    let pick = -1
    for (let i = 0; i < state.length; i += 1) {
      if (state[i]!.bonus > 0n) continue
      if (pick < 0 || state[i]!.remainder > state[pick]!.remainder) pick = i
    }
    state[pick]!.bonus = 1n
    given += 1n
  }
  return Object.fromEntries(state.map((s) => [s.id, Number(s.floor + s.bonus)]))
}

function randomBasisPoints(random: () => number, count: number): number[] {
  // choose count-1 distinct cut points in 1..9999, so every part is >= 1 and the sum is exactly 10000
  const cuts = new Set<number>()
  while (cuts.size < count - 1) cuts.add(1 + Math.floor(random() * 9999))
  const sorted = [0, ...[...cuts].sort((x, y) => x - y), 10000]
  return sorted.slice(1).map((value, index) => value - sorted[index]!)
}

function randomTotal(random: () => number): number {
  const mode = Math.floor(random() * 4)
  if (mode === 0) return 1 + Math.floor(random() * 20)
  if (mode === 1) return 1 + Math.floor(random() * 10_000)
  if (mode === 2) return 1 + Math.floor(random() * 1_000_000)
  return 1 + Math.floor(random() * 1_000_000_000)
}

describe('allocators against a reference implementation (seeded random)', () => {
  const random = mulberry32(20260715)

  it('equal: shares sum to the total, differ by at most one and match the reference', () => {
    for (let round = 0; round < 3000; round += 1) {
      const total = randomTotal(random)
      const count = 1 + Math.floor(random() * 12)
      const ids = Array.from(new Set(Array.from({ length: count }, () => guid(random))))
      const shares = splitEqual(total, ids)
      const expected = referenceEqual(total, ids)
      expect(shares.reduce((sum, s) => sum + s.amountMinor, 0)).toBe(total)
      const amounts = shares.map((s) => s.amountMinor)
      expect(Math.max(...amounts) - Math.min(...amounts)).toBeLessThanOrEqual(1)
      for (const share of shares) expect(share.amountMinor).toBe(expected[share.userId])
      expect(shares.map((s) => s.userId)).toEqual([...ids].sort())
    }
  })

  it('percentage: shares sum to the total, stay within one unit of the exact value and match the reference', () => {
    for (let round = 0; round < 3000; round += 1) {
      const total = randomTotal(random)
      const count = 1 + Math.floor(random() * 12)
      const ids = Array.from(new Set(Array.from({ length: count }, () => guid(random))))
      const bps = randomBasisPoints(random, ids.length)
      const entries = ids.map((id, index) => ({ id, bp: bps[index]! }))
      const shares = splitPercentage(total, entries.map((e) => ({ userId: e.id, basisPoints: e.bp })))!
      const expected = referencePercentage(total, entries)
      expect(shares.reduce((sum, s) => sum + s.amountMinor, 0)).toBe(total)
      for (const share of shares) {
        expect(share.amountMinor).toBe(expected[share.userId])
        const bp = entries.find((e) => e.id === share.userId)!.bp
        const exact = (BigInt(total) * BigInt(bp)) / 10000n
        expect(BigInt(share.amountMinor) - exact === 0n || BigInt(share.amountMinor) - exact === 1n).toBe(true)
      }
    }
  })

  it('exact: valid exactly when the amounts add up', () => {
    for (let round = 0; round < 1000; round += 1) {
      const total = randomTotal(random)
      const count = 1 + Math.floor(random() * 8)
      const ids = Array.from(new Set(Array.from({ length: count }, () => guid(random))))
      const cuts = Array.from({ length: ids.length - 1 }, () => Math.floor(random() * (total + 1))).sort((x, y) => x - y)
      const parts = [0, ...cuts, total].slice(1).map((value, index) => value - [0, ...cuts, total][index]!)
      const entries = ids.map((userId, index) => ({ userId, amountMinor: parts[index]! }))
      expect(validateExact(total, entries).valid).toBe(true)
      expect(validateExact(total + 1, entries).valid).toBe(false)
      expect(validateExact(total + 1, entries).remaining).toBe(1)
    }
  })

  it('parse and format round trip for random amounts in both locales', () => {
    for (let round = 0; round < 2000; round += 1) {
      const value = Math.floor(random() * 1_000_000_000_000)
      for (const locale of [EN, NL]) {
        expect(parseAmount(formatAmountInput(value, 'EUR', locale), locale, 'EUR')).toBe(value)
        // grouped text typed by a person
        const grouped = new Intl.NumberFormat(locale, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(toDecimalString(value, 2) as unknown as number)
        expect(parseAmount(grouped, locale, 'EUR')).toBe(value)
      }
    }
  })
})
