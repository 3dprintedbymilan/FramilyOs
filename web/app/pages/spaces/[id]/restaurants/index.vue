<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.trips') })
</script>

<template>
  <ModuleShell v-slot="{ space, spaceId }" module="trips">
    <RestaurantsView :space-id="spaceId" :my-role="space.myRole" />
  </ModuleShell>
</template>
