<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
useHead({ title: t('nav.trips') })
const festivalId = String(route.params.festivalId)
</script>

<template>
  <ModuleShell v-slot="{ space, spaceId }" module="trips">
    <FestivalDetail :space-id="spaceId" :festival-id="festivalId" :my-role="space.myRole" />
  </ModuleShell>
</template>
