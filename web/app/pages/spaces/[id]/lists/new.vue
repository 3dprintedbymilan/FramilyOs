<script setup lang="ts">
import type { ListSummary } from '~/utils/lists'

const { t } = useI18n()
const router = useRouter()
useHead({ title: t('lists.form.createTitle') })

function onSaved(list: ListSummary) {
  void router.push(`/spaces/${list.spaceId}/lists/${list.id}`)
}
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="lists">
    <NuxtLink :to="`/spaces/${spaceId}/lists`" class="back tap-link">{{ t('lists.backToList') }}</NuxtLink>
    <h2>{{ t('lists.form.createTitle') }}</h2>
    <ListForm :space-id="spaceId" @saved="onSaved" />
  </ModuleShell>
</template>
