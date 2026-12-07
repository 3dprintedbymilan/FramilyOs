import type { Page, Route } from '@playwright/test'
import { profile } from './mockApi'

export interface MockMember {
  userId: string
  displayName: string
  hasAvatar: boolean
  role: 'Owner' | 'Admin' | 'Member'
  joinedAt: string
}

export interface MockSpace {
  id: string
  name: string
  description: string | null
  type: string
  createdAt: string
  members: MockMember[]
  modules: { key: string, enabled: boolean }[]
  invites: { id: string, expiresAt: string, maxUses: number, usedCount: number, revoked: boolean, createdByDisplayName: string }[]
  status?: 'Active' | 'Archived'
}

export const allModules = ['feed', 'events', 'memories', 'calendar', 'expenses', 'polls', 'lists', 'quotes', 'trips', 'games', 'wrapped', 'couple']

export function member(userId: string, displayName: string, role: MockMember['role']): MockMember {
  return { userId, displayName, hasAvatar: false, role, joinedAt: '2026-02-01T00:00:00Z' }
}

export function makeSpace(id: string, name: string, myRole: MockMember['role'], enabled: string[] = ['feed', 'events', 'memories']): MockSpace {
  const others = [member('22222222-2222-2222-2222-222222222222', 'Alex', myRole === 'Owner' ? 'Member' : 'Owner')]
  if (myRole !== 'Admin') {
    others.push(member('33333333-3333-3333-3333-333333333333', 'Sam', 'Admin'))
  }
  else {
    others.push(member('33333333-3333-3333-3333-333333333333', 'Sam', 'Member'))
  }
  return {
    id,
    name,
    description: 'Weekend crew',
    type: 'Friends',
    createdAt: '2026-02-01T00:00:00Z',
    members: [member(profile.id, profile.displayName, myRole), ...others],
    modules: allModules.map((key) => ({ key, enabled: enabled.includes(key) })),
    invites: [],
  }
}

export interface Calls {
  method: string
  path: string
  body: unknown
}

export interface SpacesMock {
  spaces: MockSpace[]
  calls: Calls[]
  invitePreview: { status: number, body: unknown, joinStatus?: number, joinBody?: unknown }
}

const myRole = (space: MockSpace) => space.members.find((m) => m.userId === profile.id)!.role

function summary(space: MockSpace) {
  return {
    id: space.id,
    name: space.name,
    type: space.type,
    memberCount: space.members.length,
    myRole: myRole(space),
    memberPreview: space.members.slice(0, 3).map((m) => ({ userId: m.userId, displayName: m.displayName, hasAvatar: false })),
  }
}

function detail(space: MockSpace) {
  return {
    id: space.id,
    name: space.name,
    description: space.description,
    type: space.type,
    createdAt: space.createdAt,
    myRole: myRole(space),
    memberCount: space.members.length,
    modules: space.modules,
    ...(space.status ? { status: space.status } : {}),
  }
}

function problem(route: Route, status: number, code?: string) {
  return route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify(code ? { code } : {}) })
}

export async function mockSpacesApi(page: Page, initial: MockSpace[] = []): Promise<SpacesMock> {
  const state: SpacesMock = {
    spaces: initial,
    calls: [],
    invitePreview: { status: 404, body: { code: 'invite_invalid' } },
  }

  await page.route(/\/api\/spaces(\/|\?|$)/, async (route) => {
    const request = route.request()
    const method = request.method()
    const url = new URL(request.url())
    const path = url.pathname.replace(/^\/api\/spaces\/?/, '')
    const parts = path ? path.split('/') : []
    const body = request.postData() ? request.postDataJSON() : undefined
    state.calls.push({ method, path, body })

    if (parts[0] === 'invites' && parts[1]) {
      if (method === 'GET') {
        return route.fulfill({ status: state.invitePreview.status, contentType: 'application/json', body: JSON.stringify(state.invitePreview.body) })
      }
      const status = state.invitePreview.joinStatus ?? 200
      return route.fulfill({
        status,
        contentType: status === 200 ? 'application/json' : 'application/problem+json',
        body: JSON.stringify(state.invitePreview.joinBody ?? summary(state.spaces[0] ?? makeSpace('joined', 'Joined', 'Member'))),
      })
    }

    if (parts.length === 0) {
      if (method === 'GET') {
        return route.fulfill({ json: state.spaces.filter((s) => s.members.some((m) => m.userId === profile.id)).map(summary) })
      }
      const created = makeSpace('new-space', body.name, 'Owner', ['memories'])
      created.type = body.type
      created.description = body.description ?? null
      created.members = [member(profile.id, profile.displayName, 'Owner')]
      state.spaces.unshift(created)
      return route.fulfill({ status: 201, json: detail(created) })
    }

    const space = state.spaces.find((s) => s.id === parts[0] && s.members.some((m) => m.userId === profile.id))
    if (!space) return problem(route, 404)
    const role = myRole(space)
    const admin = role !== 'Member'
    const sub = parts[1]

    if (!sub) {
      if (method === 'GET') return route.fulfill({ json: detail(space) })
      if (!admin) return problem(route, 403, 'forbidden')
      space.name = body.name
      space.description = body.description ?? null
      return route.fulfill({ json: detail(space) })
    }
    if (sub === 'memories' && parts[2] === 'highlights' && method === 'GET') return route.fulfill({ json: [] })
    if (sub === 'members' && parts.length === 2) return route.fulfill({ json: space.members })
    if (sub === 'members' && parts[3] === 'role') {
      if (role !== 'Owner') return problem(route, 403, 'forbidden')
      space.members.find((m) => m.userId === parts[2])!.role = body.role
      return route.fulfill({ status: 204 })
    }
    if (sub === 'members' && method === 'DELETE') {
      const target = space.members.find((m) => m.userId === parts[2])
      if (!target || !(role === 'Owner' || (role === 'Admin' && target.role === 'Member'))) return problem(route, 403, 'forbidden')
      space.members = space.members.filter((m) => m !== target)
      return route.fulfill({ status: 204 })
    }
    if (sub === 'leave') {
      if (role === 'Owner' && space.members.length > 1) return problem(route, 409, 'last_owner')
      space.members = space.members.filter((m) => m.userId !== profile.id)
      state.spaces = state.spaces.filter((s) => s !== space || s.members.length > 0)
      return route.fulfill({ status: 204 })
    }
    if (sub === 'transfer-ownership') {
      if (role !== 'Owner') return problem(route, 403, 'forbidden')
      space.members.find((m) => m.userId === profile.id)!.role = 'Admin'
      space.members.find((m) => m.userId === body.userId)!.role = 'Owner'
      return route.fulfill({ status: 204 })
    }
    if (sub === 'modules' && method === 'PUT') {
      if (!admin) return problem(route, 403, 'forbidden')
      const target = space.modules.find((m) => m.key === parts[2])
      if (!target) return problem(route, 404, 'unknown_module')
      target.enabled = body.enabled
      return route.fulfill({ status: 204 })
    }
    if (sub === 'invites') {
      if (!admin) return problem(route, 403, 'forbidden')
      if (method === 'GET') return route.fulfill({ json: space.invites })
      if (method === 'POST') {
        const id = `invite-${space.invites.length + 1}`
        space.invites.push({
          id,
          expiresAt: new Date(Date.now() + (body.expiresInDays ?? 7) * 86_400_000).toISOString(),
          maxUses: body.maxUses ?? 1,
          usedCount: 0,
          revoked: false,
          createdByDisplayName: profile.displayName,
        })
        return route.fulfill({
          status: 201,
          json: { id, code: 'secretcode', link: 'https://framily.test/join/secretcode', expiresAt: space.invites.at(-1)!.expiresAt, maxUses: body.maxUses ?? 1 },
        })
      }
      space.invites.find((i) => i.id === parts[2])!.revoked = true
      return route.fulfill({ status: 204 })
    }
    return problem(route, 404)
  })

  return state
}
