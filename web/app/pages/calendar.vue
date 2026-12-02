<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.calendar') })
</script>

<template>
  <div class="page">
    <h1>{{ t('nav.calendar') }}</h1>
    <CalendarView />
  </div>
</template>

<style scoped>
.page { display: grid; gap: var(--space-4); }
.page h1 { margin: 0; }
</style>
