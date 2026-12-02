<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.lists') })
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="lists">
    <ListOverview :space-id="spaceId" />
  </ModuleShell>
</template>
