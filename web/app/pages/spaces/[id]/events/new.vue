<script setup lang="ts">
import type { EventItem } from '~/utils/events'

const { t } = useI18n()
const router = useRouter()
useHead({ title: t('events.form.createTitle') })

function onSaved(event: EventItem) {
  void router.push(`/spaces/${event.spaceId}/events/${event.id}`)
}
</script>

<template>
  <EventsShell v-slot="{ spaceId }">
    <NuxtLink :to="`/spaces/${spaceId}/events`" class="back tap-link">{{ t('events.detail.back') }}</NuxtLink>
    <h2>{{ t('events.form.createTitle') }}</h2>
    <EventForm :space-id="spaceId" @saved="onSaved" />
  </EventsShell>
</template>
