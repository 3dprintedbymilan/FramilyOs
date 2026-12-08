<script setup lang="ts">
definePageMeta({ layout: 'auth' })
const { t, locale } = useI18n()
useHead({ title: t('auth.registerTitle') })

const route = useRoute()
const api = useApi()
const { login } = useAuth()

const email = ref('')
const displayName = ref('')
const password = ref('')
const inviteCode = ref(typeof route.query.invite === 'string' ? route.query.invite : '')
const loading = ref(false)
const fields = ref<Record<string, string>>({})
const error = ref('')
const checkInbox = ref(false)
const joinedSpaceId = ref<string | null>(null)
const resent = ref(false)

async function resend() {
  await api.post('/api/accounts/email/resend', { email: email.value })
  resent.value = true
}

async function submit() {
  loading.value = true
  fields.value = {}
  error.value = ''
  try {
    const created = await api.post<{ id: string, spaceId?: string | null }>('/api/accounts/register', {
      email: email.value,
      password: password.value,
      displayName: displayName.value,
      inviteCode: inviteCode.value,
      locale: locale.value,
    })
    joinedSpaceId.value = created.spaceId ?? null
  }
  catch (caught) {
    const apiError = toApiError(caught)
    fields.value = apiError.fields
    if (!Object.keys(apiError.fields).length) {
      error.value = apiError.status === 429 ? t('auth.errors.tooMany') : t('auth.errors.generic')
    }
    loading.value = false
    return
  }

  try {
    await login(email.value, password.value)
    await navigateTo(joinedSpaceId.value ? `/spaces/${joinedSpaceId.value}` : '/')
  }
  catch {
    checkInbox.value = true
  }
  finally {
    loading.value = false
  }
}
</script>

<template>
  <BaseCard class="auth-card">
    <template v-if="checkInbox">
      <h1>{{ t('auth.checkInboxTitle') }}</h1>
      <p>{{ t('auth.checkInboxHint', { email }) }}</p>
      <BaseButton variant="secondary" data-testid="resend-confirmation" @click="resend">{{ t('auth.resendConfirmation') }}</BaseButton>
      <p v-if="resent" role="status">{{ t('auth.confirmationSent') }}</p>
      <NuxtLink to="/login" class="tap-link">{{ t('auth.loginLink') }}</NuxtLink>
    </template>
    <template v-else>
      <h1>{{ t('auth.registerTitle') }}</h1>
      <p class="hint">{{ t('auth.inviteOnly') }}</p>
      <form class="form" @submit.prevent="submit">
        <BaseInput v-model="inviteCode" :label="t('auth.inviteCode')" :error="fields.inviteCode" />
        <BaseInput v-model="displayName" :label="t('auth.displayName')" :error="fields.displayName" />
        <BaseInput v-model="email" :label="t('auth.email')" type="email" :error="fields.email" />
        <BaseInput v-model="password" :label="t('auth.passwordNew')" type="password" :error="fields.password" />
        <p v-if="error" class="form__error" role="alert">{{ error }}</p>
        <BaseButton type="submit" :loading="loading">{{ t('auth.registerAction') }}</BaseButton>
      </form>
      <p class="links"><NuxtLink to="/login">{{ t('auth.loginLink') }}</NuxtLink></p>
      <LegalLinks />
    </template>
  </BaseCard>
</template>

<style scoped>
.auth-card { width: min(440px, 100%); }
.form { display: grid; gap: var(--space-4); }
.form__error { margin: 0; color: var(--danger); }
.hint { color: var(--text-muted); margin-top: 0; }
.links { margin: var(--space-4) 0 0; }
</style>
