<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
useHead({ title: t('nav.lists') })
const listId = String(route.params.listId)
</script>

<template>
  <ModuleShell v-slot="{ space, spaceId }" module="lists">
    <ListDetailView :space-id="spaceId" :list-id="listId" :my-role="space.myRole" />
  </ModuleShell>
</template>
