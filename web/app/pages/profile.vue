<script setup lang="ts">
interface InviteSummary {
  id: string
  expiresAt: string
  maxUses: number
  usedCount: number
  revoked: boolean
}

const { t } = useI18n()
useHead({ title: t('nav.profile') })

const api = useApi()
const { user, apply, logout } = useAuth()

const form = reactive({
  displayName: user.value?.displayName ?? '',
  birthday: user.value?.birthday ?? '',
  locale: user.value?.locale ?? 'en',
  theme: user.value?.theme ?? 'system',
})
const saving = ref(false)
const saved = ref(false)
const fields = ref<Record<string, string>>({})

async function save() {
  saving.value = true
  saved.value = false
  fields.value = {}
  try {
    const profile = await api.put<Profile>('/api/accounts/me', {
      displayName: form.displayName,
      birthday: form.birthday || null,
      locale: form.locale,
      theme: form.theme,
    })
    apply(profile)
    saved.value = true
  }
  catch (caught) {
    fields.value = toApiError(caught).fields
  }
  finally {
    saving.value = false
  }
}

const invites = ref<InviteSummary[]>([])
const newInviteLink = ref('')
const inviteError = ref('')
const maxUses = ref(1)

async function loadInvites() {
  invites.value = await api.get<InviteSummary[]>('/api/accounts/invites')
}

async function createInvite() {
  inviteError.value = ''
  try {
    const created = await api.post<{ link: string }>('/api/accounts/invites', { maxUses: maxUses.value })
    newInviteLink.value = created.link
    await loadInvites()
  }
  catch (caught) {
    inviteError.value = toApiError(caught).code === 'too_many_invites' ? t('profile.invites.tooMany') : t('auth.errors.generic')
  }
}

async function revokeInvite(id: string) {
  await api.del(`/api/accounts/invites/${id}`)
  await loadInvites()
}

onMounted(() => {
  void loadInvites().catch(() => undefined)
})

const deleteOpen = ref(false)
const deletePassword = ref('')
const deleteError = ref('')
const deleting = ref(false)

async function deleteAccount() {
  deleting.value = true
  deleteError.value = ''
  try {
    await api.del('/api/accounts/me', { password: deletePassword.value })
    user.value = null
    deleteOpen.value = false
    await navigateTo('/login')
  }
  catch (caught) {
    deleteError.value = toApiError(caught).code === 'invalid_password' ? t('profile.delete.wrongPassword') : t('auth.errors.generic')
  }
  finally {
    deleting.value = false
  }
}
</script>

<template>
  <div class="stack">
    <h1>{{ t('nav.profile') }}</h1>

    <BaseCard>
      <h2>{{ t('profile.details') }}</h2>
      <p class="muted">{{ user?.email }}</p>
      <form class="form" @submit.prevent="save">
        <BaseInput v-model="form.displayName" :label="t('auth.displayName')" :error="fields.displayName" />
        <BaseInput v-model="form.birthday" :label="t('profile.birthday')" type="date" :error="fields.birthday" />
        <div class="field">
          <label for="profile-locale">{{ t('common.language') }}</label>
          <select id="profile-locale" v-model="form.locale" class="select">
            <option value="en">English</option>
            <option value="nl">Nederlands</option>
          </select>
        </div>
        <div class="field">
          <label for="profile-theme">{{ t('theme.label') }}</label>
          <select id="profile-theme" v-model="form.theme" class="select">
            <option value="system">{{ t('theme.system') }}</option>
            <option value="light">{{ t('theme.light') }}</option>
            <option value="dark">{{ t('theme.dark') }}</option>
          </select>
        </div>
        <div class="actions">
          <BaseButton type="submit" :loading="saving">{{ t('profile.save') }}</BaseButton>
          <span v-if="saved" role="status">{{ t('profile.saved') }}</span>
        </div>
      </form>
    </BaseCard>

    <BaseCard>
      <h2>{{ t('profile.invites.title') }}</h2>
      <p class="muted">{{ t('profile.invites.hint') }}</p>
      <div class="actions">
        <label class="visually-hidden" for="invite-uses">{{ t('profile.invites.uses') }}</label>
        <select id="invite-uses" v-model.number="maxUses" class="select">
          <option :value="1">{{ t('profile.invites.oneUse') }}</option>
          <option :value="5">{{ t('profile.invites.fiveUses') }}</option>
        </select>
        <BaseButton variant="secondary" @click="createInvite">{{ t('profile.invites.create') }}</BaseButton>
      </div>
      <p v-if="inviteError" class="error" role="alert">{{ inviteError }}</p>
      <div v-if="newInviteLink" class="new-invite">
        <label for="invite-link">{{ t('profile.invites.link') }}</label>
        <input id="invite-link" class="select" readonly :value="newInviteLink" @focus="($event.target as HTMLInputElement).select()">
      </div>
      <ul v-if="invites.length" class="invites">
        <li v-for="invite in invites" :key="invite.id">
          <span>{{ new Date(invite.expiresAt).toLocaleDateString() }} · {{ invite.usedCount }}/{{ invite.maxUses }}</span>
          <StatusBadge v-if="invite.revoked" tone="danger">{{ t('profile.invites.revoked') }}</StatusBadge>
          <BaseButton v-else variant="ghost" @click="revokeInvite(invite.id)">{{ t('profile.invites.revoke') }}</BaseButton>
        </li>
      </ul>
    </BaseCard>

    <BaseCard>
      <h2>{{ t('profile.data.title') }}</h2>
      <p class="muted">{{ t('profile.data.hint') }}</p>
      <a class="download tap-link" href="/api/accounts/me/export" download="framily-export.json">{{ t('profile.data.export') }}</a>
    </BaseCard>

    <BaseCard>
      <h2>{{ t('profile.session') }}</h2>
      <BaseButton variant="secondary" @click="logout">{{ t('auth.logout') }}</BaseButton>
    </BaseCard>

    <BaseCard class="danger">
      <h2>{{ t('profile.delete.title') }}</h2>
      <p class="muted">{{ t('profile.delete.hint') }}</p>
      <BaseButton variant="secondary" @click="deleteOpen = true">{{ t('profile.delete.action') }}</BaseButton>
    </BaseCard>

    <BaseDialog v-model="deleteOpen" :title="t('profile.delete.title')">
      <p>{{ t('profile.delete.confirm') }}</p>
      <BaseInput v-model="deletePassword" :label="t('auth.password')" type="password" />
      <p v-if="deleteError" class="error" role="alert">{{ deleteError }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="deleteOpen = false">{{ t('common.close') }}</BaseButton>
        <BaseButton :loading="deleting" data-testid="confirm-delete" @click="deleteAccount">{{ t('profile.delete.action') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.stack { display: grid; gap: var(--space-5); max-width: 640px; }
.form { display: grid; gap: var(--space-4); }
.field { display: grid; gap: var(--space-1); }
.field label { font-weight: 600; font-size: 0.9rem; }
.select { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); align-items: center; }
.muted { color: var(--text-muted); margin-top: 0; }
.error { color: var(--danger); margin: var(--space-2) 0 0; }
.new-invite { display: grid; gap: var(--space-1); margin-top: var(--space-3); }
.invites { list-style: none; padding: 0; margin: var(--space-4) 0 0; display: grid; gap: var(--space-2); }
.invites li { display: flex; justify-content: space-between; align-items: center; gap: var(--space-3); }
.download { display: inline-block; padding: var(--space-2) 0; }
.danger { border-color: var(--danger); }
</style>
