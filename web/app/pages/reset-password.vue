<script setup lang="ts">
definePageMeta({ layout: 'auth' })
const { t } = useI18n()
useHead({ title: t('auth.resetTitle') })

const route = useRoute()
const api = useApi()
const password = ref('')
const loading = ref(false)
const fields = ref<Record<string, string>>({})
const error = ref('')
const done = ref(false)

async function submit() {
  loading.value = true
  fields.value = {}
  error.value = ''
  try {
    await api.post('/api/accounts/password/reset', {
      email: String(route.query.email ?? ''),
      token: String(route.query.token ?? ''),
      newPassword: password.value,
    })
    done.value = true
  }
  catch (caught) {
    const apiError = toApiError(caught)
    fields.value = apiError.fields
    if (apiError.code === 'invalid_token') {
      error.value = t('auth.errors.invalidLink')
    }
  }
  finally {
    loading.value = false
  }
}
</script>

<template>
  <BaseCard class="auth-card">
    <h1>{{ t('auth.resetTitle') }}</h1>
    <template v-if="done">
      <p role="status">{{ t('auth.resetDone') }}</p>
      <NuxtLink to="/login">{{ t('auth.loginLink') }}</NuxtLink>
    </template>
    <form v-else class="form" @submit.prevent="submit">
      <BaseInput v-model="password" :label="t('auth.passwordNew')" type="password" :error="fields.newPassword" />
      <p v-if="error" class="form__error" role="alert">{{ error }}</p>
      <BaseButton type="submit" :loading="loading">{{ t('auth.resetAction') }}</BaseButton>
    </form>
  </BaseCard>
</template>

<style scoped>
.auth-card { width: min(440px, 100%); }
.form { display: grid; gap: var(--space-4); }
.form__error { margin: 0; color: var(--danger); }
</style>
