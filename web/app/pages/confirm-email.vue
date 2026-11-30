<script setup lang="ts">
definePageMeta({ layout: 'auth' })
const { t } = useI18n()
useHead({ title: t('auth.confirmTitle') })

const route = useRoute()
const api = useApi()
const status = ref<'working' | 'ok' | 'failed'>('working')

onMounted(async () => {
  try {
    await api.post('/api/accounts/email/confirm', {
      userId: String(route.query.userId ?? ''),
      token: String(route.query.token ?? ''),
    })
    status.value = 'ok'
  }
  catch {
    status.value = 'failed'
  }
})
</script>

<template>
  <BaseCard class="auth-card">
    <h1>{{ t('auth.confirmTitle') }}</h1>
    <LoadingState v-if="status === 'working'" />
    <p v-else-if="status === 'ok'" role="status">{{ t('auth.confirmDone') }}</p>
    <p v-else role="alert">{{ t('auth.errors.invalidLink') }}</p>
    <NuxtLink v-if="status !== 'working'" to="/login">{{ t('auth.loginLink') }}</NuxtLink>
  </BaseCard>
</template>

<style scoped>
.auth-card { width: min(440px, 100%); }
</style>
