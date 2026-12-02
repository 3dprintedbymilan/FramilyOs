<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('notifications.title') })
</script>

<template>
  <div class="page">
    <div class="head">
      <h1>{{ t('notifications.title') }}</h1>
      <NuxtLink to="/profile/notifications" class="settings tap-link" data-testid="notification-settings-link">{{ t('notificationSettings.link') }}</NuxtLink>
    </div>
    <NotificationList />
  </div>
</template>

<style scoped>
.page { display: grid; gap: var(--space-3); }
.page h1 { margin: 0; }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.settings { display: inline-flex; align-items: center; min-height: 44px; }
</style>
