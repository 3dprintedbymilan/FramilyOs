<script setup lang="ts">
import type { Trip } from '~/utils/trips'
import { formatDateRange, tripCountdown, tripStatusTone } from '~/utils/trips'

const props = defineProps<{ trip: Trip, today: string }>()
const { t } = useI18n()
const locale = useDateLocale()
const { name } = useAuthorText()

const range = computed(() => formatDateRange(props.trip.startDate, props.trip.endDate, locale.value))
const countdown = computed(() => tripCountdown(props.trip, props.today))
const countdownText = computed(() => {
  const value = countdown.value
  switch (value.kind) {
    case 'until': return t('trips.countdown.until', { n: value.days }, value.days)
    case 'today': return t('trips.countdown.today')
    case 'ongoing': return t('trips.countdown.ongoing', { day: value.day, total: value.total })
    case 'ended': return props.trip.status === 'Cancelled' ? '' : t('trips.countdown.ended', { n: value.days }, value.days)
    default: return ''
  }
})
const shown = computed(() => props.trip.participants.slice(0, 4))
const extra = computed(() => Math.max(0, props.trip.participants.length - shown.value.length))
</script>

<template>
  <article class="card" data-testid="trip-card" :data-trip-id="trip.id">
    <svg class="card__cover tp-icon" viewBox="0 0 24 24" width="28" height="28" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M3 12l18-8-6 17-3-7z" /></svg>
    <div class="card__body">
      <h3 class="card__title">
        <NuxtLink :to="`/spaces/${trip.spaceId}/trips/${trip.id}`" class="card__link" data-testid="trip-link">{{ trip.name }}</NuxtLink>
      </h3>
      <p v-if="trip.destination" class="card__line tp-wrap" data-testid="trip-destination">{{ trip.destination }}</p>
      <p v-if="range" class="card__line" data-testid="trip-dates">{{ range }}</p>
      <p v-else class="card__line">{{ t('trips.noDates') }}</p>
      <p class="tp-row card__badges">
        <StatusBadge :tone="tripStatusTone(trip.status)" data-testid="trip-status">{{ t(`trips.status.${trip.status}`) }}</StatusBadge>
        <span v-if="countdownText" class="card__count" data-testid="trip-countdown">{{ countdownText }}</span>
      </p>
      <ul v-if="trip.participants.length" class="people" :aria-label="t('trips.participantsLabel')">
        <li v-for="(person, index) in shown" :key="person.userId ?? `p${index}`"><MemberAvatar :name="name(person)" /></li>
        <li v-if="extra" class="people__more" :aria-label="t('trips.moreParticipants', { n: extra })">+{{ extra }}</li>
      </ul>
    </div>
  </article>
</template>

<style scoped>
.card { display: flex; gap: var(--space-3); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-lg); box-shadow: var(--shadow); min-width: 0; }
.card__cover { margin-top: var(--space-3); }
.card__body { display: grid; gap: var(--space-1); min-width: 0; flex: 1 1 auto; }
.card__title { margin: 0; font-size: 1.1rem; overflow-wrap: anywhere; }
.card__link { display: inline-flex; align-items: center; min-height: 44px; color: var(--text); text-decoration: none; }
.card__line { margin: 0; color: var(--text-muted); }
.card__badges { margin: 0; }
.card__count { font-weight: 600; }
.people { list-style: none; margin: 0; padding: 0; display: flex; align-items: center; }
.people li + li { margin-left: -8px; }
.people__more { margin-left: 4px !important; color: var(--text-muted); font-size: 0.85rem; }
@media (hover: hover) {
  .card__link:hover { text-decoration: underline; }
}
</style>
