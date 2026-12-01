import { describe, expect, it } from 'vitest'
import { createUploadPool } from '../../app/utils/uploadPool'

function deferred() {
  let resolve!: () => void
  let reject!: (error: Error) => void
  const promise = new Promise<void>((res, rej) => {
    resolve = res
    reject = rej
  })
  return { promise, resolve, reject }
}

const tick = () => new Promise((resolve) => setTimeout(resolve, 0))

describe('createUploadPool', () => {
  it('never runs more tasks than the concurrency limit', async () => {
    const pool = createUploadPool(2)
    const gates = Array.from({ length: 5 }, () => deferred())
    let running = 0
    let peak = 0
    const finished: Promise<boolean>[] = gates.map((gate) => pool.run(async () => {
      running += 1
      peak = Math.max(peak, running)
      await gate.promise
      running -= 1
    }))
    await tick()
    expect(pool.active).toBe(2)
    expect(pool.pending).toBe(3)
    for (const gate of gates) {
      gate.resolve()
      await tick()
    }
    expect(await Promise.all(finished)).toEqual([true, true, true, true, true])
    expect(peak).toBe(2)
    expect(pool.active).toBe(0)
  })

  it('starts the next task as soon as a slot frees up, in order', async () => {
    const pool = createUploadPool(2)
    const order: number[] = []
    const gates = [deferred(), deferred(), deferred()]
    const all = gates.map((gate, index) => pool.run(async () => {
      order.push(index)
      await gate.promise
    }))
    await tick()
    expect(order).toEqual([0, 1])
    gates[1]!.resolve()
    await tick()
    expect(order).toEqual([0, 1, 2])
    gates[0]!.resolve()
    gates[2]!.resolve()
    await Promise.all(all)
  })

  it('keeps going when a task fails', async () => {
    const pool = createUploadPool(1)
    const results: string[] = []
    const first = pool.run(async () => {
      throw new Error('boom')
    })
    const second = pool.run(async () => {
      results.push('second')
    })
    expect(await Promise.all([first, second])).toEqual([true, true])
    expect(results).toEqual(['second'])
  })

  it('drops waiting tasks on cancel but lets running ones finish', async () => {
    const pool = createUploadPool(1)
    const gate = deferred()
    const ran: string[] = []
    const running = pool.run(async () => {
      ran.push('running')
      await gate.promise
    })
    const waiting = pool.run(async () => {
      ran.push('waiting')
    })
    await tick()
    expect(pool.cancelPending()).toBe(1)
    expect(await waiting).toBe(false)
    gate.resolve()
    expect(await running).toBe(true)
    expect(ran).toEqual(['running'])
  })

  it('accepts new work after a cancel and treats a zero limit as one', async () => {
    const pool = createUploadPool(0)
    pool.cancelPending()
    let done = false
    expect(await pool.run(async () => {
      done = true
    })).toBe(true)
    expect(done).toBe(true)
  })
})
