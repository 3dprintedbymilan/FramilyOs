<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('notifications.title') })
</script>

<template>
  <div class="page">
    <h1>{{ t('notifications.title') }}</h1>
    <NotificationList />
  </div>
</template>

<style scoped>
.page { display: grid; gap: var(--space-3); }
.page h1 { margin: 0; }
</style>
