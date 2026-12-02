<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.trips') })
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="trips">
    <FestivalList :space-id="spaceId" />
  </ModuleShell>
</template>
