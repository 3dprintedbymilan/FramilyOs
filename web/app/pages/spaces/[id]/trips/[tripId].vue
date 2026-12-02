<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
useHead({ title: t('nav.trips') })
const tripId = String(route.params.tripId)
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="trips">
    <TripDetail :space-id="spaceId" :trip-id="tripId" />
  </ModuleShell>
</template>
