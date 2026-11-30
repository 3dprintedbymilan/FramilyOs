import { describe, expect, it } from 'vitest'
import {
  canChangeRoleOf,
  canEditSpace,
  canManageInvites,
  canRemoveMember,
  canTransferTo,
  clampInt,
  enabledModuleKeys,
  inviteStatus,
  isModuleKey,
  leaveOutcome,
  memberInitial,
} from '../../app/utils/spaces'
import { isPublicPath } from '../../app/utils/publicPaths'

describe('role permissions', () => {
  const other = (role: 'Owner' | 'Admin' | 'Member') => ({ role, isSelf: false })

  it('lets only admins and the owner edit and invite', () => {
    expect(canEditSpace('Owner')).toBe(true)
    expect(canEditSpace('Admin')).toBe(true)
    expect(canEditSpace('Member')).toBe(false)
    expect(canManageInvites('Member')).toBe(false)
  })

  it('follows the removal matrix', () => {
    expect(canRemoveMember('Owner', other('Admin'))).toBe(true)
    expect(canRemoveMember('Owner', other('Member'))).toBe(true)
    expect(canRemoveMember('Admin', other('Member'))).toBe(true)
    expect(canRemoveMember('Admin', other('Admin'))).toBe(false)
    expect(canRemoveMember('Admin', other('Owner'))).toBe(false)
    expect(canRemoveMember('Member', other('Member'))).toBe(false)
    expect(canRemoveMember('Owner', { role: 'Owner', isSelf: true })).toBe(false)
  })

  it('lets only the owner change roles and transfer ownership', () => {
    expect(canChangeRoleOf('Owner', other('Member'))).toBe(true)
    expect(canChangeRoleOf('Owner', { role: 'Owner', isSelf: true })).toBe(false)
    expect(canChangeRoleOf('Admin', other('Member'))).toBe(false)
    expect(canTransferTo('Owner', other('Admin'))).toBe(true)
    expect(canTransferTo('Owner', { role: 'Owner', isSelf: true })).toBe(false)
    expect(canTransferTo('Admin', other('Member'))).toBe(false)
  })

  it('decides what leaving does', () => {
    expect(leaveOutcome('Member', 5)).toBe('leave')
    expect(leaveOutcome('Admin', 2)).toBe('leave')
    expect(leaveOutcome('Owner', 3)).toBe('transferFirst')
    expect(leaveOutcome('Owner', 1)).toBe('deletesSpace')
  })
})

describe('invites', () => {
  const now = new Date('2026-06-01T12:00:00Z')
  const base = { expiresAt: '2026-06-05T12:00:00Z', maxUses: 3, usedCount: 1, revoked: false }

  it('derives the status', () => {
    expect(inviteStatus(base, now)).toBe('active')
    expect(inviteStatus({ ...base, revoked: true }, now)).toBe('revoked')
    expect(inviteStatus({ ...base, expiresAt: '2026-05-30T00:00:00Z' }, now)).toBe('expired')
    expect(inviteStatus({ ...base, usedCount: 3 }, now)).toBe('usedUp')
  })

  it('clamps numeric input', () => {
    expect(clampInt('5', 1, 50, 1)).toBe(5)
    expect(clampInt('500', 1, 50, 1)).toBe(50)
    expect(clampInt('0', 1, 30, 7)).toBe(1)
    expect(clampInt('abc', 1, 30, 7)).toBe(7)
    expect(clampInt(12, 1, 30, 7)).toBe(12)
  })
})

describe('helpers', () => {
  it('builds avatar initials', () => {
    expect(memberInitial('jamie')).toBe('J')
    expect(memberInitial('  émile')).toBe('É')
    expect(memberInitial('')).toBe('?')
  })

  it('lists enabled modules in order', () => {
    expect(enabledModuleKeys([
      { key: 'feed', enabled: true },
      { key: 'polls', enabled: false },
      { key: 'trips', enabled: true },
    ])).toEqual(['feed', 'trips'])
  })

  it('knows module keys', () => {
    expect(isModuleKey('events')).toBe(true)
    expect(isModuleKey('nope')).toBe(false)
  })
})

describe('public paths', () => {
  it('keeps invite links public', () => {
    expect(isPublicPath('/join/abc123')).toBe(true)
    expect(isPublicPath('/login')).toBe(true)
    expect(isPublicPath('/join')).toBe(false)
    expect(isPublicPath('/join/a/b')).toBe(false)
    expect(isPublicPath('/spaces')).toBe(false)
  })
})
