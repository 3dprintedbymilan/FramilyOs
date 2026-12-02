<script setup lang="ts">
import type { Trip } from '~/utils/trips'
import { formatDateRange, tripStatusTone } from '~/utils/trips'

import type { SpaceRole } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, tripId: string, myRole: SpaceRole }>()

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const locale = useDateLocale()
const tripsApi = useTripsApi(props.spaceId)

const trip = ref<Trip | null>(null)
const loading = ref(true)
const failed = ref(false)
const notFound = ref(false)

const tabs = ['overview', 'itinerary', 'bookings', 'budget', 'packing'] as const
type TabKey = (typeof tabs)[number]
const tab = computed<TabKey>(() => (tabs as readonly string[]).includes(String(route.query.tab)) ? (route.query.tab as TabKey) : 'overview')

async function load() {
  loading.value = true
  failed.value = false
  notFound.value = false
  try {
    trip.value = await tripsApi.get(props.tripId)
  }
  catch (caught) {
    if (toApiError(caught).status === 404) notFound.value = true
    else failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function refresh() {
  try {
    trip.value = await tripsApi.get(props.tripId)
  }
  catch { /* keep what is on screen */ }
}

function onUpdated(next: Trip) {
  trip.value = next
}

function onDeleted() {
  void router.push(`/spaces/${props.spaceId}/trips`)
}

const heading = computed(() => (trip.value ? formatDateRange(trip.value.startDate, trip.value.endDate, locale.value) : ''))

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="tp-stack">
    <NuxtLink :to="`/spaces/${spaceId}/trips`" class="tp-tap back" data-testid="back-to-trips">{{ t('trips.backToTrips') }}</NuxtLink>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="trip-not-found">
      <EmptyState :title="t('trips.notFoundTitle')" :hint="t('trips.notFoundHint')" />
    </BaseCard>
    <BaseCard v-else-if="failed || !trip"><ErrorState :message="t('trips.loadFailed')" @retry="load" /></BaseCard>

    <template v-else>
      <header class="head">
        <h2 class="head__title tp-wrap" data-testid="trip-title">{{ trip.name }}</h2>
        <p class="tp-row head__meta">
          <StatusBadge :tone="tripStatusTone(trip.status)" data-testid="trip-status">{{ t(`trips.status.${trip.status}`) }}</StatusBadge>
          <span v-if="trip.destination" class="tp-wrap">{{ trip.destination }}</span>
          <span v-if="heading" class="tp-muted">{{ heading }}</span>
        </p>
      </header>

      <nav class="tp-tabs" :aria-label="t('trips.sections.label')" data-testid="trip-sections">
        <NuxtLink
          v-for="key in tabs"
          :key="key"
          :to="{ query: key === 'overview' ? {} : { tab: key } }"
          replace
          class="tp-tab"
          :aria-current="tab === key ? 'page' : undefined"
          :data-testid="`section-${key}`"
        >
          {{ t(`trips.sections.${key}`) }}
        </NuxtLink>
      </nav>

      <TripOverview v-if="tab === 'overview'" :space-id="spaceId" :trip="trip" @updated="onUpdated" @deleted="onDeleted" />
      <TripItinerary v-else-if="tab === 'itinerary'" :space-id="spaceId" :trip="trip" @changed="refresh" />
      <TripBookings v-else-if="tab === 'bookings'" :space-id="spaceId" :trip="trip" @changed="refresh" />
      <TripBudget v-else-if="tab === 'budget'" :space-id="spaceId" :trip="trip" />
      <TripPacking v-else :space-id="spaceId" :trip="trip" :my-role="myRole" @changed="refresh" />
    </template>
  </div>
</template>

<style scoped>
.back { justify-self: start; padding-left: 0; }
.head__title { margin: 0; }
.head__meta { margin: var(--space-2) 0 0; }
</style>
