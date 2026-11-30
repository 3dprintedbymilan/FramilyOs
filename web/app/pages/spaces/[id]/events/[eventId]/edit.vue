<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
const eventId = String(route.params.eventId)
useHead({ title: t('events.form.editTitle') })
</script>

<template>
  <EventsShell v-slot="{ spaceId }">
    <EventEditor :space-id="spaceId" :event-id="eventId" />
  </EventsShell>
</template>
