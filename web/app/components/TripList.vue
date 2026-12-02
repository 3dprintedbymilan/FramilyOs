<script setup lang="ts">
import type { Trip } from '~/utils/trips'
import { splitTrips } from '~/utils/trips'

const props = defineProps<{ spaceId: string }>()

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const tripsApi = useTripsApi(props.spaceId)
const today = todayKey()

const tab = computed<'upcoming' | 'past'>(() => (route.query.tab === 'past' ? 'past' : 'upcoming'))
const paged = usePagedList<Trip>((cursor) => tripsApi.list({ cursor }), (trip) => trip.id)
const groups = computed(() => splitTrips(paged.items.value))
const shown = computed(() => groups.value[tab.value])

function setTab(next: 'upcoming' | 'past') {
  void router.replace({ query: next === 'past' ? { tab: 'past' } : {} })
}

onMounted(() => {
  void paged.load()
})
</script>

<template>
  <div class="tp-stack">
    <div class="tp-row tp-row--between">
      <h2 class="title">{{ t('nav.trips') }}</h2>
      <NuxtLink :to="`/spaces/${spaceId}/trips/new`" class="tp-link-btn" data-testid="new-trip">{{ t('trips.new') }}</NuxtLink>
    </div>
    <TripsNav :space-id="spaceId" current="trips" />

    <div class="tp-tabs" role="group" :aria-label="t('trips.tabsLabel')">
      <button type="button" class="tp-tab" :aria-pressed="tab === 'upcoming'" data-testid="tab-upcoming" @click="setTab('upcoming')">
        {{ t('trips.tabs.upcoming') }} ({{ groups.upcoming.length }})
      </button>
      <button type="button" class="tp-tab" :aria-pressed="tab === 'past'" data-testid="tab-past" @click="setTab('past')">
        {{ t('trips.tabs.past') }} ({{ groups.past.length }})
      </button>
    </div>

    <LoadingState v-if="paged.loading.value" />
    <BaseCard v-else-if="paged.failed.value"><ErrorState :message="t('trips.loadFailed')" @retry="paged.load" /></BaseCard>
    <BaseCard v-else-if="!shown.length && !paged.hasMore.value" data-testid="trips-empty">
      <EmptyState :title="t(tab === 'past' ? 'trips.empty.pastTitle' : 'trips.empty.title')" :hint="t(tab === 'past' ? 'trips.empty.pastHint' : 'trips.empty.hint')" />
    </BaseCard>
    <template v-else>
      <ul class="tp-list" data-testid="trip-list">
        <li v-for="trip in shown" :key="trip.id"><TripCard :trip="trip" :today="today" /></li>
      </ul>
      <div v-if="paged.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="paged.loadingMore.value" data-testid="load-more" @click="paged.loadMore">
          {{ paged.loadingMore.value ? t('trips.loadingMore') : t('trips.loadMore') }}
        </BaseButton>
        <p v-if="paged.moreFailed.value" class="tp-error" role="alert">{{ t('trips.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.title { margin: 0; }
.more { display: grid; justify-items: start; gap: var(--space-2); }
</style>
