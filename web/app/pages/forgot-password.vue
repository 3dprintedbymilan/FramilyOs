<script setup lang="ts">
definePageMeta({ layout: 'auth' })
const { t } = useI18n()
useHead({ title: t('auth.forgotTitle') })

const api = useApi()
const email = ref('')
const loading = ref(false)
const sent = ref(false)

async function submit() {
  loading.value = true
  try {
    await api.post('/api/accounts/password/forgot', { email: email.value })
  }
  finally {
    sent.value = true
    loading.value = false
  }
}
</script>

<template>
  <BaseCard class="auth-card">
    <h1>{{ t('auth.forgotTitle') }}</h1>
    <p v-if="sent" role="status">{{ t('auth.forgotSent') }}</p>
    <form v-else class="form" @submit.prevent="submit">
      <p class="hint">{{ t('auth.forgotHint') }}</p>
      <BaseInput v-model="email" :label="t('auth.email')" type="email" />
      <BaseButton type="submit" :loading="loading">{{ t('auth.forgotAction') }}</BaseButton>
    </form>
    <p class="links"><NuxtLink to="/login">{{ t('auth.loginLink') }}</NuxtLink></p>
  </BaseCard>
</template>

<style scoped>
.auth-card { width: min(440px, 100%); }
.form { display: grid; gap: var(--space-4); }
.hint { color: var(--text-muted); margin: 0; }
.links { margin: var(--space-4) 0 0; }
</style>
