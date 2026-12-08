<script setup lang="ts">
definePageMeta({ layout: 'auth' })
const { t } = useI18n()
useHead({ title: t('auth.loginTitle') })

const route = useRoute()
const { login } = useAuth()
const api = useApi()

const email = ref('')
const password = ref('')
const loading = ref(false)
const error = ref('')
const needsConfirmation = ref(false)
const resent = ref(false)

async function submit() {
  loading.value = true
  error.value = ''
  needsConfirmation.value = false
  try {
    await login(email.value, password.value)
    const redirect = typeof route.query.redirect === 'string' && route.query.redirect.startsWith('/') ? route.query.redirect : '/'
    await navigateTo(redirect)
  }
  catch (caught) {
    const apiError = toApiError(caught)
    if (apiError.code === 'email_not_confirmed') {
      needsConfirmation.value = true
    }
    else if (apiError.status === 423) {
      error.value = t('auth.errors.locked')
    }
    else if (apiError.status === 429) {
      error.value = t('auth.errors.tooMany')
    }
    else {
      error.value = t('auth.errors.invalidCredentials')
    }
  }
  finally {
    loading.value = false
  }
}

async function resend() {
  await api.post('/api/accounts/email/resend', { email: email.value })
  resent.value = true
}
</script>

<template>
  <BaseCard class="auth-card">
    <h1>{{ t('auth.loginTitle') }}</h1>
    <form class="form" @submit.prevent="submit">
      <BaseInput v-model="email" :label="t('auth.email')" type="email" />
      <BaseInput v-model="password" :label="t('auth.password')" type="password" />
      <p v-if="error" class="form__error" role="alert">{{ error }}</p>
      <div v-if="needsConfirmation" class="form__notice" role="alert">
        <p>{{ t('auth.errors.notConfirmed') }}</p>
        <BaseButton variant="secondary" @click="resend">{{ t('auth.resendConfirmation') }}</BaseButton>
        <p v-if="resent">{{ t('auth.confirmationSent') }}</p>
      </div>
      <BaseButton type="submit" :loading="loading">{{ t('auth.loginAction') }}</BaseButton>
    </form>
    <p class="links">
      <NuxtLink to="/forgot-password">{{ t('auth.forgotLink') }}</NuxtLink>
      <NuxtLink to="/register">{{ t('auth.registerLink') }}</NuxtLink>
    </p>
    <LegalLinks />
  </BaseCard>
</template>

<style scoped>
.auth-card { width: min(440px, 100%); }
.form { display: grid; gap: var(--space-4); }
.form__error { margin: 0; color: var(--danger); }
.form__notice { background: var(--surface-2); padding: var(--space-3); border-radius: var(--radius-md); display: grid; gap: var(--space-2); }
.form__notice p { margin: 0; }
.links { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 0 var(--space-4); margin: var(--space-3) 0 0; }
</style>
