<script setup lang="ts">
const route = useRoute()
const eventId = String(route.params.eventId)
</script>

<template>
  <EventsShell v-slot="{ spaceId }">
    <EventDetail :space-id="spaceId" :event-id="eventId" />
  </EventsShell>
</template>
