export interface UploadPool {
  /** Resolves true once the task has run, or false if it was cancelled while still waiting. */
  run: (task: () => Promise<void>) => Promise<boolean>
  cancelPending: () => number
  readonly active: number
  readonly pending: number
}

export function createUploadPool(concurrency: number): UploadPool {
  const limit = Math.max(1, Math.floor(concurrency))
  const waiting: { task: () => Promise<void>, resolve: (ran: boolean) => void }[] = []
  let active = 0

  function pump() {
    while (active < limit && waiting.length > 0) {
      const next = waiting.shift()!
      active += 1
      void next.task().catch(() => undefined).finally(() => {
        active -= 1
        next.resolve(true)
        pump()
      })
    }
  }

  return {
    run(task) {
      return new Promise<boolean>((resolve) => {
        waiting.push({ task, resolve })
        pump()
      })
    },
    cancelPending() {
      const dropped = waiting.splice(0, waiting.length)
      for (const entry of dropped) entry.resolve(false)
      return dropped.length
    },
    get active() {
      return active
    },
    get pending() {
      return waiting.length
    },
  }
}
