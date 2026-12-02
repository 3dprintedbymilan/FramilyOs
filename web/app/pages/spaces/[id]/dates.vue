<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('calendar.dates.title') })
</script>

<template>
  <ModuleShell v-slot="{ space, spaceId }" module="calendar">
    <ImportantDatesView :space-id="spaceId" :space-type="space.type" />
  </ModuleShell>
</template>
