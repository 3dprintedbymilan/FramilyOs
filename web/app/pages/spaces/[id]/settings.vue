<script setup lang="ts">
import {
  canEditSpace,
  canManageInvites,
  clampInt,
  inviteStatus,
  moduleKeys,
  type CreatedInvite,
  type InviteSummary,
  type SpaceDetail,
} from '~/utils/spaces'

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const api = useApi()
const { space, loading, notFound, failed, reload } = useSpace(id)
useHead({ title: t('spaces.settings.title') })

const isAdmin = computed(() => !!space.value && canEditSpace(space.value.myRole))

const details = reactive({ name: '', description: '' })
watch(space, (value) => {
  if (value) {
    details.name = value.name
    details.description = value.description ?? ''
  }
}, { immediate: true })

const saving = ref(false)
const saved = ref(false)
const fields = ref<Record<string, string>>({})
const detailsError = ref('')

async function saveDetails() {
  saving.value = true
  saved.value = false
  fields.value = {}
  detailsError.value = ''
  try {
    space.value = await api.put<SpaceDetail>(`/api/spaces/${id}`, {
      name: details.name.trim(),
      description: details.description.trim() || null,
    })
    saved.value = true
  }
  catch (caught) {
    const apiError = toApiError(caught)
    fields.value = apiError.fields
    if (!Object.keys(apiError.fields).length) {
      detailsError.value = apiError.status === 403 ? t('spaces.errors.forbidden') : t('auth.errors.generic')
    }
  }
  finally {
    saving.value = false
  }
}

const moduleError = ref('')
const pendingModule = ref('')

function isEnabled(key: string) {
  return !!space.value?.modules.find((module) => module.key === key && module.enabled)
}

async function toggleModule(key: string, enabled: boolean) {
  moduleError.value = ''
  pendingModule.value = key
  try {
    await api.put(`/api/spaces/${id}/modules/${key}`, { enabled })
    const target = space.value?.modules.find((module) => module.key === key)
    if (target) {
      target.enabled = enabled
    }
    else if (space.value) {
      space.value.modules.push({ key: key as (typeof moduleKeys)[number], enabled })
    }
  }
  catch (caught) {
    moduleError.value = toApiError(caught).status === 403 ? t('spaces.errors.forbidden') : t('auth.errors.generic')
    await reload()
  }
  finally {
    pendingModule.value = ''
  }
}

const invites = ref<InviteSummary[]>([])
const invitesError = ref(false)
const inviteForm = reactive({ maxUses: '1', expiresInDays: '7' })
const inviteError = ref('')
const creating = ref(false)
const createdInvite = ref<CreatedInvite | null>(null)
const copied = ref(false)

async function loadInvites() {
  try {
    invites.value = await api.get<InviteSummary[]>(`/api/spaces/${id}/invites`)
    invitesError.value = false
  }
  catch {
    invitesError.value = true
  }
}

watch(isAdmin, (value) => {
  if (value) void loadInvites()
}, { immediate: true })

async function createInvite() {
  creating.value = true
  inviteError.value = ''
  copied.value = false
  try {
    createdInvite.value = await api.post<CreatedInvite>(`/api/spaces/${id}/invites`, {
      maxUses: clampInt(inviteForm.maxUses, 1, 50, 1),
      expiresInDays: clampInt(inviteForm.expiresInDays, 1, 30, 7),
    })
    await loadInvites()
  }
  catch (caught) {
    const apiError = toApiError(caught)
    inviteError.value = apiError.status === 403 ? t('spaces.errors.forbidden') : t('auth.errors.generic')
  }
  finally {
    creating.value = false
  }
}

async function copyLink() {
  const link = createdInvite.value?.link
  if (!link) return
  try {
    await navigator.clipboard.writeText(link)
    copied.value = true
  }
  catch {
    const input = document.getElementById('new-invite-link') as HTMLInputElement | null
    input?.select()
  }
}

async function revoke(invite: InviteSummary) {
  inviteError.value = ''
  try {
    await api.del(`/api/spaces/${id}/invites/${invite.id}`)
  }
  catch {
    inviteError.value = t('auth.errors.generic')
  }
  await loadInvites()
}

function statusTone(status: ReturnType<typeof inviteStatus>) {
  return status === 'active' ? 'success' : status === 'usedUp' ? 'neutral' : 'danger'
}

const formatter = computed(() => new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' }))
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <template v-if="space">
      <BaseCard v-if="!isAdmin" data-testid="settings-readonly">
        <p class="muted">{{ t('spaces.settings.adminsOnly') }}</p>
      </BaseCard>

      <template v-else>
        <BaseCard>
          <h2>{{ t('spaces.settings.details') }}</h2>
          <form class="form" @submit.prevent="saveDetails">
            <BaseInput v-model="details.name" :label="t('spaces.fields.name')" :error="fields.name" />
            <div class="field">
              <label for="settings-description">{{ t('spaces.fields.description') }}</label>
              <textarea id="settings-description" v-model="details.description" class="textarea" rows="3" maxlength="300" />
              <p v-if="fields.description" class="error" role="alert">{{ fields.description }}</p>
            </div>
            <p v-if="detailsError" class="error" role="alert">{{ detailsError }}</p>
            <div class="actions">
              <BaseButton type="submit" :loading="saving">{{ t('profile.save') }}</BaseButton>
              <span v-if="saved" role="status">{{ t('profile.saved') }}</span>
            </div>
          </form>
        </BaseCard>

        <BaseCard>
          <h2>{{ t('spaces.settings.modules') }}</h2>
          <p class="muted">{{ t('spaces.settings.modulesHint') }}</p>
          <p v-if="moduleError" class="error" role="alert">{{ moduleError }}</p>
          <ul class="toggles">
            <li v-for="key in moduleKeys" :key="key">
              <label class="toggle">
                <input
                  type="checkbox"
                  :checked="isEnabled(key)"
                  :disabled="pendingModule === key"
                  :data-testid="`module-toggle-${key}`"
                  @change="toggleModule(key, ($event.target as HTMLInputElement).checked)"
                >
                <span>{{ t(`nav.${key}`) }}</span>
              </label>
            </li>
          </ul>
        </BaseCard>

        <BaseCard v-if="canManageInvites(space.myRole)">
          <h2>{{ t('spaces.invites.title') }}</h2>
          <p class="muted">{{ t('spaces.invites.hint') }}</p>
          <form class="invite-form" @submit.prevent="createInvite">
            <BaseInput v-model="inviteForm.maxUses" type="number" :label="t('spaces.invites.maxUses')" />
            <BaseInput v-model="inviteForm.expiresInDays" type="number" :label="t('spaces.invites.expiresInDays')" />
            <BaseButton type="submit" :loading="creating">{{ t('spaces.invites.create') }}</BaseButton>
          </form>
          <p v-if="inviteError" class="error" role="alert">{{ inviteError }}</p>

          <div v-if="createdInvite" class="new-invite" data-testid="new-invite">
            <label for="new-invite-link">{{ t('spaces.invites.linkOnce') }}</label>
            <div class="copy-row">
              <input id="new-invite-link" class="input" readonly :value="createdInvite.link" @focus="($event.target as HTMLInputElement).select()">
              <BaseButton variant="secondary" @click="copyLink">{{ copied ? t('spaces.invites.copied') : t('spaces.invites.copy') }}</BaseButton>
            </div>
            <BaseButton variant="ghost" @click="createdInvite = null">{{ t('spaces.invites.hideLink') }}</BaseButton>
          </div>

          <p v-if="invitesError" class="error" role="alert">{{ t('auth.errors.generic') }}</p>
          <p v-else-if="!invites.length" class="muted">{{ t('spaces.invites.none') }}</p>
          <ul v-else class="invites" data-testid="invite-list">
            <li v-for="invite in invites" :key="invite.id" data-testid="invite-row">
              <span class="invite__info">
                {{ t('spaces.invites.expires', { date: formatter.format(new Date(invite.expiresAt)) }) }}
                · {{ t('spaces.invites.used', { used: invite.usedCount, max: invite.maxUses }) }}
                · {{ invite.createdByDisplayName }}
              </span>
              <StatusBadge :tone="statusTone(inviteStatus(invite))">{{ t(`spaces.invites.status.${inviteStatus(invite)}`) }}</StatusBadge>
              <BaseButton v-if="inviteStatus(invite) === 'active'" variant="ghost" @click="revoke(invite)">
                {{ t('profile.invites.revoke') }}
              </BaseButton>
            </li>
          </ul>
        </BaseCard>
      </template>
    </template>
  </SpaceShell>
</template>

<style scoped>
.muted { color: var(--text-muted); margin-top: 0; }
.error { margin: 0; color: var(--danger); font-size: 0.9rem; }
.form { display: grid; gap: var(--space-4); }
.field { display: grid; gap: var(--space-1); }
.field label { font-weight: 600; font-size: 0.9rem; }
.textarea, .input { padding: var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; }
.input { min-height: 44px; flex: 1; min-width: 0; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); align-items: center; }
.toggles { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-1); grid-template-columns: repeat(auto-fill, minmax(min(100%, 140px), 1fr)); }
.toggle { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; cursor: pointer; }
.toggle input { flex: none; width: 22px; height: 22px; accent-color: var(--accent); }
.invite-form { display: grid; gap: var(--space-3); grid-template-columns: repeat(auto-fit, minmax(160px, 1fr)); align-items: end; }
.new-invite { display: grid; gap: var(--space-2); margin: var(--space-4) 0; padding: var(--space-3); background: var(--surface-2); border-radius: var(--radius-md); }
.new-invite label { font-weight: 600; }
.copy-row { display: flex; gap: var(--space-2); flex-wrap: wrap; }
.invites { list-style: none; margin: var(--space-4) 0 0; padding: 0; display: grid; gap: var(--space-3); }
.invites li { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.invite__info { flex: 1 1 200px; overflow-wrap: anywhere; }
</style>
