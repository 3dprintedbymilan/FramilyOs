import { randomUUID } from 'node:crypto'
import { expect, test as base } from '@playwright/test'
import type { APIRequestContext, BrowserContext, Page } from '@playwright/test'

export const bootstrapInviteCode = process.env.SMOKE_BOOTSTRAP_CODE ?? 'smoke-bootstrap-code'
export const password = 'smoke-test-password-1'

export const pixel = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==',
  'base64',
)

export function image(name: string) {
  return { name, mimeType: 'image/png', buffer: pixel }
}

export function unique(prefix: string) {
  return `${prefix}-${randomUUID().slice(0, 8)}`
}

export interface Actor {
  name: string
  email: string
  context: BrowserContext
  page: Page
  request: APIRequestContext
}

export interface SpaceInfo {
  id: string
  name: string
}

async function expectOk(response: { ok(): boolean, status(): number, url(): string, text(): Promise<string> }) {
  if (!response.ok()) throw new Error(`${response.url()} answered ${response.status()}: ${await response.text()}`)
}

interface Fixtures {
  newActor: (label: string) => Promise<Actor>
  createSpaceAs: (actor: Actor, name?: string) => Promise<SpaceInfo>
  joinSpaceAs: (owner: Actor, space: SpaceInfo, member: Actor) => Promise<void>
}

export const test = base.extend<Fixtures>({
  // An account created straight through the API (fast setup), signed in inside its own browser context.
  newActor: async ({ browser }, use) => {
    const actors: Actor[] = []
    await use(async (label) => {
      const context = await browser.newContext()
      const page = await context.newPage()
      const name = unique(label)
      const email = `${name}@smoke.test`.toLowerCase()
      const register = await context.request.post('/api/accounts/register', {
        data: { email, password, displayName: name, inviteCode: bootstrapInviteCode, locale: 'en' },
      })
      await expectOk(register)
      await expectOk(await context.request.post('/api/accounts/login', { data: { email, password } }))
      const actor = { name, email, context, page, request: context.request }
      actors.push(actor)
      return actor
    })
    for (const actor of actors) await actor.context.close()
  },

  createSpaceAs: async ({}, use) => {
    await use(async (actor, name = unique('Space')) => {
      const response = await actor.request.post('/api/spaces', { data: { name, type: 'Friends', description: '' } })
      await expectOk(response)
      const space = (await response.json()) as { id: string }
      return { id: space.id, name }
    })
  },

  joinSpaceAs: async ({}, use) => {
    await use(async (owner, space, member) => {
      const invite = await owner.request.post(`/api/spaces/${space.id}/invites`, { data: { maxUses: 5, expiresInDays: 1 } })
      await expectOk(invite)
      const { code } = (await invite.json()) as { code: string }
      await expectOk(await member.request.post(`/api/spaces/invites/${encodeURIComponent(code)}/join`))
    })
  },
})

export { expect }

// Server-rendered pages accept input before Vue hydrates and hydration then resets typed values, so wait for it.
export async function waitForHydration(page: Page) {
  await page.waitForFunction(() => {
    const nuxt = (window as unknown as { useNuxtApp?: () => { isHydrating?: boolean } }).useNuxtApp?.()
    return !!nuxt && nuxt.isHydrating === false
  })
}

export async function go(page: Page, path: string) {
  await page.goto(path)
  await waitForHydration(page)
}

// The unread count is polled every 60 s; a reload re-fetches it on demand so tests never wait for the timer.
export async function reloadUntilUnread(page: Page) {
  await expect(async () => {
    await page.reload()
    await expect(page.getByTestId('notification-bell').first()).toHaveAttribute('aria-label', /Notifications, \d+\+? unread/, { timeout: 3_000 })
  }).toPass({ timeout: 30_000 })
}
