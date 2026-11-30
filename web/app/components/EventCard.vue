<script setup lang="ts">
import type { EventItem } from '~/utils/events'

const props = defineProps<{ event: EventItem, spaceName?: string }>()

const { t, localeProperties } = useI18n()
const when = computed(() => formatEventWhen(props.event, localeProperties.value.language ?? 'en'))
const full = computed(() => isFull(props.event))
</script>

<template>
  <NuxtLink :to="`/spaces/${event.spaceId}/events/${event.id}`" class="card" data-testid="event-card">
    <img v-if="event.coverImageUrl" :src="event.coverImageUrl" alt="" class="card__thumb" loading="lazy">
    <span v-else class="card__thumb card__thumb--empty" aria-hidden="true">
      <svg viewBox="0 0 24 24" width="28" height="28" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M5 5h14v15H5zM5 9h14M9 3v4M15 3v4" /></svg>
    </span>
    <span class="card__main">
      <span class="card__title" data-testid="event-title">{{ event.title }}</span>
      <span class="card__when" data-testid="event-when">
        <time :datetime="event.startsAt">{{ when.text }}</time>
        <span v-if="when.zoneLabel" class="card__zone">({{ when.zoneLabel }})</span>
        <StatusBadge v-if="event.allDay">{{ t('events.allDay') }}</StatusBadge>
      </span>
      <span v-if="spaceName" class="card__location">{{ t('events.homeIn', { space: spaceName }) }}</span>
      <span v-if="event.location" class="card__location" data-testid="event-location">{{ event.location }}</span>
      <span class="card__meta">
        <span data-testid="event-going">{{ t('events.going', { n: event.goingCount }) }}</span>
        <StatusBadge v-if="event.myRsvp" :tone="rsvpTone(event.myRsvp)" data-testid="event-rsvp-chip">{{ t(`events.status.${event.myRsvp}`) }}</StatusBadge>
        <StatusBadge v-if="event.rsvpClosed" tone="warning">{{ t('events.closed') }}</StatusBadge>
        <StatusBadge v-else-if="full" tone="warning">{{ t('events.full') }}</StatusBadge>
      </span>
    </span>
  </NuxtLink>
</template>

<style scoped>
.card {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  align-items: stretch;
  min-height: 44px;
  padding: var(--space-3);
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  color: var(--text);
  text-decoration: none;
}
@media (hover: hover) {
  .card:hover { border-color: var(--accent); }
}
.card__thumb {
  display: block;
  width: 100%;
  height: auto;
  max-height: 260px;
  border-radius: var(--radius-md);
  object-fit: contain;
  background: var(--surface-2);
}
.card__thumb--empty { display: none; }
@media (min-width: 640px) {
  .card { flex-direction: row; align-items: flex-start; }
  .card__thumb { flex: none; width: 140px; max-height: 140px; align-self: flex-start; }
  .card__thumb--empty { display: grid; place-items: center; width: 76px; height: 76px; color: var(--accent); }
}
.card__main { display: grid; gap: var(--space-1); min-width: 0; flex: 1; }
.card__title { font-weight: 700; overflow-wrap: anywhere; }
.card__when { display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; color: var(--text-muted); font-size: 0.9rem; }
.card__zone { white-space: nowrap; }
.card__location { color: var(--text-muted); font-size: 0.9rem; overflow-wrap: anywhere; }
.card__meta { display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; font-size: 0.85rem; color: var(--text-muted); }
</style>
