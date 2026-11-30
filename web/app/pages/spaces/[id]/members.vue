<script setup lang="ts">
import {
  canChangeRoleOf,
  canRemoveMember,
  canTransferTo,
  leaveOutcome,
  type SpaceMember,
} from '~/utils/spaces'

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const api = useApi()
const { user } = useAuth()
const { space, loading, notFound, failed, reload } = useSpace(id)
useHead({ title: t('spaces.members.title') })

const members = ref<SpaceMember[]>([])
const membersLoading = ref(true)
const membersFailed = ref(false)
const actionError = ref('')

async function loadMembers() {
  membersLoading.value = true
  membersFailed.value = false
  try {
    members.value = await api.get<SpaceMember[]>(`/api/spaces/${id}/members`)
  }
  catch {
    membersFailed.value = true
  }
  finally {
    membersLoading.value = false
  }
}

onMounted(() => {
  void loadMembers()
})

const myRole = computed(() => space.value?.myRole ?? 'Member')
const leave = computed(() => leaveOutcome(myRole.value, members.value.length || space.value?.memberCount || 1))

function target(member: SpaceMember) {
  return { role: member.role, isSelf: member.userId === user.value?.id }
}

function errorMessage(caught: unknown): string {
  const apiError = toApiError(caught)
  if (apiError.code === 'last_owner') return t('spaces.members.errors.lastOwner')
  if (apiError.status === 403) return t('spaces.errors.forbidden')
  if (apiError.status === 404) return t('spaces.errors.gone')
  return t('auth.errors.generic')
}

async function changeRole(member: SpaceMember, role: 'Admin' | 'Member') {
  actionError.value = ''
  try {
    await api.put(`/api/spaces/${id}/members/${member.userId}/role`, { role })
  }
  catch (caught) {
    actionError.value = errorMessage(caught)
  }
  await loadMembers()
}

type Confirm = { kind: 'remove' | 'transfer', member: SpaceMember } | { kind: 'leave' }
const confirming = ref<Confirm | null>(null)
const dialogOpen = ref(false)
const busy = ref(false)

function ask(value: Confirm) {
  confirming.value = value
  dialogOpen.value = true
}

watch(dialogOpen, (open) => {
  if (!open) confirming.value = null
})

async function runConfirmed() {
  const action = confirming.value
  if (!action) return
  busy.value = true
  actionError.value = ''
  try {
    if (action.kind === 'remove') {
      await api.del(`/api/spaces/${id}/members/${action.member.userId}`)
    }
    else if (action.kind === 'transfer') {
      await api.post(`/api/spaces/${id}/transfer-ownership`, { userId: action.member.userId })
    }
    else {
      await api.post(`/api/spaces/${id}/leave`)
      dialogOpen.value = false
      await navigateTo('/spaces')
      return
    }
    dialogOpen.value = false
    await Promise.all([loadMembers(), reload()])
  }
  catch (caught) {
    dialogOpen.value = false
    actionError.value = errorMessage(caught)
    await loadMembers()
  }
  finally {
    busy.value = false
  }
}

const dialogTitle = computed(() => {
  const action = confirming.value
  if (!action) return ''
  return t(`spaces.members.confirm.${action.kind}Title`)
})

const dialogText = computed(() => {
  const action = confirming.value
  if (!action) return ''
  if (action.kind === 'leave') {
    return leave.value === 'deletesSpace' ? t('spaces.members.confirm.leaveDeletes') : t('spaces.members.confirm.leaveText')
  }
  return t(`spaces.members.confirm.${action.kind}Text`, { name: action.member.displayName })
})
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <BaseCard v-if="space">
      <h2>{{ t('spaces.members.title') }}</h2>
      <p v-if="actionError" class="error" role="alert">{{ actionError }}</p>
      <LoadingState v-if="membersLoading" />
      <ErrorState v-else-if="membersFailed" @retry="loadMembers" />
      <ul v-else class="members" data-testid="member-list">
        <li v-for="member in members" :key="member.userId" class="member" data-testid="member-row">
          <MemberAvatar :name="member.displayName" />
          <span class="member__name">
            {{ member.displayName }}
            <span v-if="member.userId === user?.id" class="muted">({{ t('spaces.members.you') }})</span>
          </span>
          <StatusBadge :tone="member.role === 'Owner' ? 'success' : member.role === 'Admin' ? 'warning' : 'neutral'">
            {{ t(`spaces.roles.${member.role}`) }}
          </StatusBadge>
          <span class="member__actions">
            <BaseButton
              v-if="canChangeRoleOf(myRole, target(member)) && member.role === 'Member'"
              variant="secondary"
              @click="changeRole(member, 'Admin')"
            >
              {{ t('spaces.members.makeAdmin') }}
            </BaseButton>
            <BaseButton
              v-if="canChangeRoleOf(myRole, target(member)) && member.role === 'Admin'"
              variant="secondary"
              @click="changeRole(member, 'Member')"
            >
              {{ t('spaces.members.makeMember') }}
            </BaseButton>
            <BaseButton v-if="canTransferTo(myRole, target(member))" variant="secondary" @click="ask({ kind: 'transfer', member })">
              {{ t('spaces.members.transfer') }}
            </BaseButton>
            <BaseButton v-if="canRemoveMember(myRole, target(member))" variant="ghost" @click="ask({ kind: 'remove', member })">
              {{ t('spaces.members.remove') }}
            </BaseButton>
          </span>
        </li>
      </ul>
    </BaseCard>

    <BaseCard v-if="space">
      <h2>{{ t('spaces.members.leaveTitle') }}</h2>
      <p v-if="leave === 'transferFirst'" class="muted" data-testid="transfer-first">{{ t('spaces.members.transferFirst') }}</p>
      <BaseButton v-else variant="secondary" data-testid="leave" @click="ask({ kind: 'leave' })">
        {{ t('spaces.members.leave') }}
      </BaseButton>
    </BaseCard>

    <BaseDialog v-model="dialogOpen" :title="dialogTitle">
      <p>{{ dialogText }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="dialogOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="busy" data-testid="confirm-action" @click="runConfirmed">{{ t('common.confirm') }}</BaseButton>
      </template>
    </BaseDialog>
  </SpaceShell>
</template>

<style scoped>
.members { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.member { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); padding-bottom: var(--space-3); border-bottom: 1px solid var(--border); }
.member:last-child { border-bottom: 0; padding-bottom: 0; }
.member__name { flex: 1 1 140px; font-weight: 600; overflow-wrap: anywhere; }
.member__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.muted { color: var(--text-muted); font-weight: 400; }
p.muted { margin: 0; }
.error { color: var(--danger); margin: 0 0 var(--space-3); }
</style>
