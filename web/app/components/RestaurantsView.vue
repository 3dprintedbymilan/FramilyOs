<script setup lang="ts">
import type { Restaurant, RestaurantFilters, RestaurantFormErrors, RestaurantStatus } from '~/utils/restaurants'
import {
  applyRestaurantFavorite, buildVisitedBody, defaultRestaurantFilters, effectiveRestaurantSearch, hasRestaurantFilters, mapRestaurantServerFields, maxRestaurants, ratings,
  restaurantErrorKey, validateVisited,
} from '~/utils/restaurants'
import { hasTripErrors } from '~/utils/trips'
import type { SpaceRole } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, myRole: SpaceRole }>()

const { t } = useI18n()
const { meId } = useAuthorText()
const api = useRestaurantsApi(props.spaceId)
const today = todayKey()

const filters = reactive<RestaurantFilters>(defaultRestaurantFilters())
const searchInput = ref('')
const paged = usePagedList<Restaurant>((cursor) => api.list(filters, cursor), (item) => item.id)

const adding = ref(false)
const editingId = ref<string | null>(null)
const error = ref('')
const announcement = ref('')
const busyIds = ref<Set<string>>(new Set())
const pick = ref<Restaurant | null>(null)
const picking = ref(false)
const pickNone = ref(false)

const visiting = ref<Restaurant | null>(null)
const visitDialog = ref(false)
const visitDate = ref(today)
const visitRating = ref<number | null>(null)
const visitError = ref('')
const visitBusy = ref(false)

const filtered = computed(() => hasRestaurantFilters(filters))
const canManage = (item: Restaurant) => item.createdBy.userId === meId.value || props.myRole !== 'Member'
const full = computed(() => paged.items.value.length >= maxRestaurants)

let timer: ReturnType<typeof setTimeout> | undefined
watch(searchInput, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => {
    if (effectiveRestaurantSearch(value) !== effectiveRestaurantSearch(filters.search)) filters.search = value
  }, 300)
})
watch(() => [filters.status, filters.search, filters.city, filters.favorites], () => {
  void paged.load()
})
onMounted(() => {
  void paged.load()
})
onBeforeUnmount(() => clearTimeout(timer))

let cityTimer: ReturnType<typeof setTimeout> | undefined
const cityInput = ref('')
watch(cityInput, (value) => {
  clearTimeout(cityTimer)
  cityTimer = setTimeout(() => {
    filters.city = value
  }, 300)
})
onBeforeUnmount(() => clearTimeout(cityTimer))

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

function fail(caught: unknown, fallback: string) {
  error.value = t(restaurantErrorKey(toApiError(caught), fallback))
}

function setStatus(status: RestaurantStatus) {
  filters.status = status
  pick.value = null
  pickNone.value = false
}

function clearFilters() {
  searchInput.value = ''
  cityInput.value = ''
  Object.assign(filters, { search: '', city: '', favorites: false })
}

async function saveNew(body: Record<string, unknown>): Promise<RestaurantFormErrors | null> {
  error.value = ''
  try {
    const created = await api.create(body)
    adding.value = false
    if (filters.status === 'Wishlist' && !filtered.value) paged.prepend(created)
    else void paged.load()
    say(t('restaurants.announceAdded', { name: created.name }))
    return null
  }
  catch (caught) {
    const mapped = mapRestaurantServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'restaurants.errors.saveFailed')
    return {}
  }
}

async function saveEdit(item: Restaurant, body: Record<string, unknown>): Promise<RestaurantFormErrors | null> {
  error.value = ''
  try {
    paged.replace(await api.update(item.id, body))
    editingId.value = null
    say(t('restaurants.announceSaved', { name: String(body.name) }))
    return null
  }
  catch (caught) {
    const mapped = mapRestaurantServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'restaurants.errors.saveFailed')
    return {}
  }
}

async function remove(item: Restaurant) {
  error.value = ''
  try {
    await api.remove(item.id)
    paged.remove(item.id)
    if (pick.value?.id === item.id) pick.value = null
    say(t('restaurants.announceDeleted', { name: item.name }))
  }
  catch (caught) {
    fail(caught, 'restaurants.errors.deleteFailed')
  }
}

async function toggleFavorite(item: Restaurant) {
  if (busyIds.value.has(item.id)) return
  error.value = ''
  const next = !item.favoritedByMe
  const optimistic = applyRestaurantFavorite(item, next)
  paged.replace(optimistic)
  if (pick.value?.id === item.id) pick.value = optimistic
  say(next ? t('restaurants.announceFavorited', { name: item.name }) : t('restaurants.announceUnfavorited', { name: item.name }))
  busyIds.value = new Set(busyIds.value).add(item.id)
  try {
    const result = await (next ? api.favorite(item.id) : api.unfavorite(item.id))
    if (result && typeof result === 'object' && 'id' in result) {
      paged.replace(result)
      if (pick.value?.id === item.id) pick.value = result
    }
  }
  catch (caught) {
    paged.replace(item)
    if (pick.value?.id === item.id) pick.value = item
    fail(caught, 'restaurants.errors.favoriteFailed')
  }
  finally {
    const rest = new Set(busyIds.value)
    rest.delete(item.id)
    busyIds.value = rest
    if (filters.favorites && !next) paged.remove(item.id)
  }
}

async function randomPick() {
  picking.value = true
  error.value = ''
  try {
    const result = await api.random()
    pick.value = result && typeof result === 'object' && 'id' in result ? result : null
    pickNone.value = !pick.value
    say(pick.value ? t('restaurants.pickAnnounce', { name: pick.value.name }) : t('restaurants.pickNone'))
  }
  catch (caught) {
    fail(caught, 'restaurants.errors.pickFailed')
  }
  finally {
    picking.value = false
  }
}

function openVisit(item: Restaurant) {
  visiting.value = item
  visitDate.value = item.visitedOn ?? today
  visitRating.value = item.rating
  visitError.value = ''
  visitDialog.value = true
}

async function saveVisit() {
  const item = visiting.value
  if (!item || visitBusy.value) return
  const issues = validateVisited({ visitedOn: visitDate.value, rating: visitRating.value }, today)
  if (issues.visitedOn) {
    visitError.value = t(issues.visitedOn)
    return
  }
  visitBusy.value = true
  visitError.value = ''
  try {
    const updated = await api.markVisited(item.id, buildVisitedBody({ visitedOn: visitDate.value, rating: visitRating.value }, today))
    visitDialog.value = false
    if (filters.status === 'Wishlist') paged.remove(item.id)
    else paged.replace(updated)
    if (pick.value?.id === item.id) pick.value = null
    say(t('restaurants.announceVisited', { name: item.name }))
  }
  catch (caught) {
    visitError.value = t(restaurantErrorKey(toApiError(caught), 'restaurants.errors.visitFailed'))
  }
  finally {
    visitBusy.value = false
  }
}
</script>

<template>
  <div class="tp-stack">
    <div class="tp-row tp-row--between">
      <h2 class="title">{{ t('nav.trips') }}</h2>
      <BaseButton v-if="!adding" :disabled="full" data-testid="add-restaurant" @click="adding = true; editingId = null">{{ t('restaurants.addNew') }}</BaseButton>
    </div>
    <TripsNav :space-id="spaceId" current="restaurants" />

    <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
    <p v-if="full" class="tp-hint">{{ t('restaurants.full', { max: maxRestaurants }) }}</p>

    <BaseCard v-if="adding">
      <RestaurantForm id-prefix="add-restaurant" :save="saveNew" @cancel="adding = false" />
    </BaseCard>

    <div class="tp-tabs" role="group" :aria-label="t('restaurants.tabsLabel')">
      <button type="button" class="tp-tab" :aria-pressed="filters.status === 'Wishlist'" data-testid="tab-wishlist" @click="setStatus('Wishlist')">{{ t('restaurants.status.Wishlist') }}</button>
      <button type="button" class="tp-tab" :aria-pressed="filters.status === 'Visited'" data-testid="tab-visited" @click="setStatus('Visited')">{{ t('restaurants.status.Visited') }}</button>
    </div>

    <div class="filters">
      <div class="tp-field">
        <label for="restaurant-search" class="tp-label">{{ t('restaurants.search') }}</label>
        <input id="restaurant-search" v-model="searchInput" class="tp-input" type="search" maxlength="60" autocomplete="off" enterkeyhint="search" data-testid="restaurant-search">
        <p class="tp-hint">{{ t('restaurants.searchHint') }}</p>
      </div>
      <div class="tp-field">
        <label for="restaurant-city-filter" class="tp-label">{{ t('restaurants.cityFilter') }}</label>
        <input id="restaurant-city-filter" v-model="cityInput" class="tp-input" type="text" maxlength="60" autocomplete="off" data-testid="restaurant-city-filter">
      </div>
      <div class="tp-row">
        <button type="button" class="tp-chip" :aria-pressed="filters.favorites" data-testid="favorites-only" @click="filters.favorites = !filters.favorites">{{ t('restaurants.favoritesOnly') }}</button>
        <BaseButton v-if="filtered" variant="ghost" data-testid="clear-filters" @click="clearFilters">{{ t('restaurants.clearFilters') }}</BaseButton>
        <BaseButton v-if="filters.status === 'Wishlist'" variant="secondary" :loading="picking" data-testid="random-pick" @click="randomPick">{{ t('restaurants.surprise') }}</BaseButton>
      </div>
    </div>

    <section v-if="pick" class="pick" aria-labelledby="pick-title" data-testid="random-result">
      <h3 id="pick-title" class="pick__title">{{ t('restaurants.pickTitle') }}</h3>
      <RestaurantCard :restaurant="pick" :can-manage="canManage(pick)" :busy="busyIds.has(pick.id)" highlight @favorite="toggleFavorite(pick)" @visit="openVisit(pick)" @edit="editingId = pick.id; pick = null" @remove="remove(pick)" />
    </section>
    <p v-else-if="pickNone" class="tp-hint" data-testid="random-none">{{ t('restaurants.pickNone') }}</p>

    <p v-if="error" class="tp-error" role="alert" data-testid="restaurants-error">{{ error }}</p>

    <LoadingState v-if="paged.loading.value" />
    <BaseCard v-else-if="paged.failed.value"><ErrorState :message="t('restaurants.loadFailed')" @retry="paged.load" /></BaseCard>
    <BaseCard v-else-if="!paged.items.value.length" data-testid="restaurants-empty">
      <EmptyState
        :title="t(filtered ? 'restaurants.empty.filteredTitle' : filters.status === 'Visited' ? 'restaurants.empty.visitedTitle' : 'restaurants.empty.title')"
        :hint="t(filtered ? 'restaurants.empty.filteredHint' : filters.status === 'Visited' ? 'restaurants.empty.visitedHint' : 'restaurants.empty.hint')"
      />
    </BaseCard>
    <template v-else>
      <ul class="tp-list" data-testid="restaurant-list">
        <template v-for="item in paged.items.value" :key="item.id">
          <li v-if="editingId === item.id"><BaseCard><RestaurantForm :id-prefix="`edit-${item.id}`" :restaurant="item" :save="(body) => saveEdit(item, body)" @cancel="editingId = null" /></BaseCard></li>
          <li v-else>
            <RestaurantCard :restaurant="item" :can-manage="canManage(item)" :busy="busyIds.has(item.id)" @favorite="toggleFavorite(item)" @visit="openVisit(item)" @edit="editingId = item.id; adding = false" @remove="remove(item)" />
          </li>
        </template>
      </ul>
      <div v-if="paged.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="paged.loadingMore.value" data-testid="load-more" @click="paged.loadMore">{{ paged.loadingMore.value ? t('trips.loadingMore') : t('trips.loadMore') }}</BaseButton>
        <p v-if="paged.moreFailed.value" class="tp-error" role="alert">{{ t('restaurants.loadMoreFailed') }}</p>
      </div>
    </template>

    <BaseDialog v-model="visitDialog" :title="t('restaurants.visited.title', { name: visiting?.name ?? '' })" data-testid="visited-dialog">
      <form id="visited-form" class="tp-stack" novalidate @submit.prevent="saveVisit">
        <div class="tp-field">
          <label for="visited-date" class="tp-label">{{ t('restaurants.visited.date') }}</label>
          <input id="visited-date" v-model="visitDate" class="tp-input" type="date" :max="today" :aria-invalid="!!visitError" data-testid="visited-date">
        </div>
        <fieldset class="ratings">
          <legend class="tp-label">{{ t('restaurants.visited.rating') }}</legend>
          <div class="tp-chips">
            <button v-for="value in ratings" :key="value" type="button" class="tp-chip rate" :aria-pressed="visitRating === value" :aria-label="t('restaurants.ratingLabel', { rating: value })" :data-testid="`rate-${value}`" @click="visitRating = visitRating === value ? null : value">{{ value }}★</button>
          </div>
          <p class="tp-hint">{{ t('restaurants.visited.ratingHint') }}</p>
        </fieldset>
        <p v-if="visitError" class="tp-error" role="alert" data-testid="visited-error">{{ visitError }}</p>
      </form>
      <template #actions>
        <BaseButton type="submit" form="visited-form" :loading="visitBusy" data-testid="save-visited">{{ t('common.save') }}</BaseButton>
        <BaseButton variant="secondary" @click="visitDialog = false">{{ t('common.cancel') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.title { margin: 0; }
.filters { display: grid; gap: var(--space-3); }
.pick { display: grid; gap: var(--space-2); }
.pick__title { margin: 0; font-size: 1rem; }
.more { display: grid; justify-items: start; gap: var(--space-2); }
.ratings { border: 0; margin: 0; padding: 0; display: grid; gap: var(--space-2); min-width: 0; }
.rate { min-width: 44px; padding: 0 var(--space-3); }
</style>
