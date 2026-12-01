<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.quotes') })
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="quotes">
    <QuotesView :space-id="spaceId" />
  </ModuleShell>
</template>
