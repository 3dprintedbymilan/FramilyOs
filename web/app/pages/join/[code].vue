<script setup lang="ts">
import type { InvitePreview, SpaceSummary } from '~/utils/spaces'

definePageMeta({ layout: 'auth' })
const { t } = useI18n()
useHead({ title: t('join.title') })

const route = useRoute()
const api = useApi()
const { user } = useAuth()
const code = String(route.params.code)

const preview = ref<InvitePreview | null>(null)
const loading = ref(true)
const state = ref<'ok' | 'invalid' | 'error'>('ok')
const joining = ref(false)
const joinError = ref('')

async function load() {
  loading.value = true
  state.value = 'ok'
  try {
    preview.value = await api.get<InvitePreview>(`/api/spaces/invites/${encodeURIComponent(code)}`)
  }
  catch (caught) {
    const apiError = toApiError(caught)
    state.value = apiError.status === 404 ? 'invalid' : 'error'
  }
  finally {
    loading.value = false
  }
}

onMounted(() => {
  void load()
})

async function join() {
  joining.value = true
  joinError.value = ''
  try {
    const space = await api.post<SpaceSummary>(`/api/spaces/invites/${encodeURIComponent(code)}/join`)
    await navigateTo(`/spaces/${space.id}`)
  }
  catch (caught) {
    const apiError = toApiError(caught)
    if (apiError.status === 409 || apiError.code === 'space_full') {
      joinError.value = t('join.errors.spaceFull')
    }
    else if (apiError.status === 404) {
      state.value = 'invalid'
    }
    else if (apiError.status === 401) {
      await navigateTo({ path: '/login', query: { redirect: `/join/${code}` } })
    }
    else {
      joinError.value = t('auth.errors.generic')
    }
  }
  finally {
    joining.value = false
  }
}
</script>

<template>
  <BaseCard class="join-card">
    <LoadingState v-if="loading" />
    <div v-else-if="state === 'invalid'" role="alert" data-testid="invite-invalid">
      <EmptyState :title="t('join.invalidTitle')" :hint="t('join.invalidHint')">
        <NuxtLink :to="user ? '/spaces' : '/login'">{{ user ? t('spaces.backToSpaces') : t('auth.loginLink') }}</NuxtLink>
      </EmptyState>
    </div>
    <ErrorState v-else-if="state === 'error' || !preview" @retry="load" />
    <div v-else class="join">
      <h1>{{ t('join.heading', { space: preview.spaceName }) }}</h1>
      <p class="muted">{{ t('join.invitedBy', { name: preview.inviterDisplayName }) }}</p>
      <p class="meta">
        <StatusBadge>{{ t(`spaces.types.${preview.type}.name`) }}</StatusBadge>
        <span>{{ t('spaces.memberCount', preview.memberCount) }}</span>
      </p>

      <template v-if="user">
        <p v-if="preview.alreadyMember" class="muted" data-testid="already-member">{{ t('join.alreadyMember') }}</p>
        <p v-if="joinError" class="error" role="alert" data-testid="join-error">{{ joinError }}</p>
        <BaseButton :loading="joining" data-testid="join" @click="join">{{ preview.alreadyMember ? t('join.openSpace') : t('join.action') }}</BaseButton>
      </template>
      <template v-else>
        <p class="muted">{{ t('join.signedOutHint') }}</p>
        <div class="actions">
          <NuxtLink :to="{ path: '/login', query: { redirect: `/join/${code}` } }" class="btn btn--primary">{{ t('auth.loginAction') }}</NuxtLink>
          <NuxtLink :to="{ path: '/register', query: { invite: code } }" class="btn btn--secondary">{{ t('auth.registerAction') }}</NuxtLink>
        </div>
      </template>
    </div>
  </BaseCard>
</template>

<style scoped>
.join-card { width: min(480px, 100%); }
.join { display: grid; gap: var(--space-3); }
.join h1 { margin: 0; overflow-wrap: anywhere; }
.muted { color: var(--text-muted); margin: 0; }
.meta { display: flex; align-items: center; gap: var(--space-2); margin: 0; color: var(--text-muted); }
.error { margin: 0; color: var(--danger); }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); }
.btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  border: 1px solid transparent;
  font-weight: 600;
  text-decoration: none;
}
.btn--primary { background: var(--accent); color: var(--accent-contrast); }
.btn--secondary { background: var(--surface-2); color: var(--text); border-color: var(--border); }
</style>
