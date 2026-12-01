<script setup lang="ts">
import type { Poll } from '~/utils/polls'

const { t } = useI18n()
const router = useRouter()
useHead({ title: t('polls.form.createTitle') })

function onSaved(poll: Poll) {
  void router.push(`/spaces/${poll.spaceId}/polls/${poll.id}`)
}
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="polls">
    <NuxtLink :to="`/spaces/${spaceId}/polls`" class="back tap-link">{{ t('polls.backToList') }}</NuxtLink>
    <h2>{{ t('polls.form.createTitle') }}</h2>
    <PollForm :space-id="spaceId" @saved="onSaved" />
  </ModuleShell>
</template>
