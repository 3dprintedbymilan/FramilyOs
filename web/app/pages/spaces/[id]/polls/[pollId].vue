<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
useHead({ title: t('nav.polls') })
const pollId = String(route.params.pollId)
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="polls">
    <PollDetail :space-id="spaceId" :poll-id="pollId" />
  </ModuleShell>
</template>
