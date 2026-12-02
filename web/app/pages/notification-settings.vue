<script setup lang="ts">
definePageMeta({ path: '/profile/notifications' })

const { t } = useI18n()
useHead({ title: t('notificationSettings.title') })
</script>

<template>
  <div class="page">
    <NuxtLink to="/profile" class="back tap-link" data-testid="settings-back">{{ t('notificationSettings.back') }}</NuxtLink>
    <h1>{{ t('notificationSettings.title') }}</h1>
    <p class="muted">{{ t('notificationSettings.hint') }}</p>
    <NotificationPrefsForm />
  </div>
</template>

<style scoped>
.page { display: grid; gap: var(--space-3); max-width: 640px; }
.page h1 { margin: 0; }
.muted { margin: 0; color: var(--text-muted); }
.back { display: inline-flex; align-items: center; min-height: 44px; }
</style>
