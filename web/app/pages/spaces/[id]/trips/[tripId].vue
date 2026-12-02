<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
useHead({ title: t('nav.trips') })
const tripId = String(route.params.tripId)
</script>

<template>
  <ModuleShell v-slot="{ space, spaceId }" module="trips">
    <TripDetail :space-id="spaceId" :trip-id="tripId" :my-role="space.myRole" />
  </ModuleShell>
</template>
