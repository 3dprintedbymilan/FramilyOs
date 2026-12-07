export const spaceTypes = ['Personal', 'Couple', 'Friends', 'Family', 'Festival'] as const
export type SpaceType = (typeof spaceTypes)[number]

export const spaceRoles = ['Owner', 'Admin', 'Member'] as const
export type SpaceRole = (typeof spaceRoles)[number]

export const moduleKeys = [
  'feed', 'events', 'memories', 'calendar', 'expenses', 'polls', 'lists', 'quotes', 'trips', 'games', 'wrapped', 'couple',
] as const
export type ModuleKey = (typeof moduleKeys)[number]

export interface MemberPreview {
  userId: string
  displayName: string
  hasAvatar: boolean
}

export interface SpaceSummary {
  id: string
  name: string
  type: SpaceType
  memberCount: number
  myRole: SpaceRole
  memberPreview: MemberPreview[]
}

export interface SpaceModule {
  key: ModuleKey
  enabled: boolean
}

export interface SpaceDetail {
  id: string
  name: string
  description: string | null
  type: SpaceType
  createdAt: string
  myRole: SpaceRole
  memberCount: number
  modules: SpaceModule[]
  /** absent on older servers; an archived space is read-only */
  status?: 'Active' | 'Archived'
}

export interface SpaceMember {
  userId: string
  displayName: string
  hasAvatar: boolean
  role: SpaceRole
  joinedAt: string
}

export interface InviteSummary {
  id: string
  expiresAt: string
  maxUses: number
  usedCount: number
  revoked: boolean
  createdByDisplayName: string
}

export interface CreatedInvite {
  id: string
  code: string
  link: string
  expiresAt: string
  maxUses: number
}

export interface InvitePreview {
  spaceName: string
  type: SpaceType
  memberCount: number
  inviterDisplayName: string
  alreadyMember?: boolean
}

export type InviteStatus = 'active' | 'revoked' | 'expired' | 'usedUp'

export function isModuleKey(value: string): value is ModuleKey {
  return (moduleKeys as readonly string[]).includes(value)
}

export function isAdminOrOwner(role: SpaceRole): boolean {
  return role === 'Owner' || role === 'Admin'
}

export function canEditSpace(role: SpaceRole): boolean {
  return isAdminOrOwner(role)
}

export function canManageInvites(role: SpaceRole): boolean {
  return isAdminOrOwner(role)
}

export function canChangeRoles(role: SpaceRole): boolean {
  return role === 'Owner'
}

export function canTransferOwnership(role: SpaceRole): boolean {
  return role === 'Owner'
}

export function canRemoveMember(myRole: SpaceRole, target: { role: SpaceRole, isSelf: boolean }): boolean {
  if (target.isSelf) return false
  if (myRole === 'Owner') return true
  if (myRole === 'Admin') return target.role === 'Member'
  return false
}

export function canChangeRoleOf(myRole: SpaceRole, target: { role: SpaceRole, isSelf: boolean }): boolean {
  return myRole === 'Owner' && !target.isSelf && target.role !== 'Owner'
}

export function canTransferTo(myRole: SpaceRole, target: { role: SpaceRole, isSelf: boolean }): boolean {
  return myRole === 'Owner' && !target.isSelf
}

export type LeaveOutcome = 'leave' | 'deletesSpace' | 'transferFirst'

export function leaveOutcome(myRole: SpaceRole, memberCount: number): LeaveOutcome {
  if (myRole !== 'Owner') return 'leave'
  return memberCount > 1 ? 'transferFirst' : 'deletesSpace'
}

export function inviteStatus(invite: Pick<InviteSummary, 'expiresAt' | 'maxUses' | 'usedCount' | 'revoked'>, now: Date = new Date()): InviteStatus {
  if (invite.revoked) return 'revoked'
  if (new Date(invite.expiresAt).getTime() <= now.getTime()) return 'expired'
  if (invite.usedCount >= invite.maxUses) return 'usedUp'
  return 'active'
}

export function memberInitial(displayName: string): string {
  const first = Array.from(displayName.trim())[0]
  return first ? first.toUpperCase() : '?'
}

export function enabledModuleKeys(modules: SpaceModule[]): ModuleKey[] {
  return modules.filter((module) => module.enabled).map((module) => module.key)
}

export function clampInt(value: string | number, min: number, max: number, fallback: number): number {
  const parsed = typeof value === 'number' ? value : Number.parseInt(value, 10)
  if (!Number.isFinite(parsed)) return fallback
  return Math.min(max, Math.max(min, Math.trunc(parsed)))
}
