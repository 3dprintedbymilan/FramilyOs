<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.calendar') })
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="calendar">
    <div class="stack">
      <div class="head">
        <h2>{{ t('nav.calendar') }}</h2>
        <NuxtLink :to="`/spaces/${spaceId}/dates`" class="tap-link" data-testid="to-dates">{{ t('calendar.dates.title') }}</NuxtLink>
      </div>
      <CalendarView :space-id="spaceId" />
    </div>
  </ModuleShell>
</template>

<style scoped>
.stack { display: grid; gap: var(--space-4); }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
</style>
