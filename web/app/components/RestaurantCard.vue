<script setup lang="ts">
import type { Restaurant } from '~/utils/restaurants'
import { priceText, ratingText } from '~/utils/restaurants'
import { hostOf, safeHttpsUrl } from '~/utils/lists'

const props = defineProps<{ restaurant: Restaurant, canManage: boolean, busy?: boolean, highlight?: boolean }>()
const emit = defineEmits<{ favorite: [], visit: [], edit: [], remove: [] }>()

const { t } = useI18n()
const locale = useDateLocale()
const confirming = ref(false)

const link = computed(() => safeHttpsUrl(props.restaurant.url))
const visitedText = computed(() => (props.restaurant.visitedOn ? formatDateKey(props.restaurant.visitedOn, locale.value) : ''))
const price = computed(() => priceText(props.restaurant.priceLevel))

function confirmRemove() {
  confirming.value = false
  emit('remove')
}
</script>

<template>
  <article class="card" :class="{ 'card--highlight': highlight }" data-testid="restaurant-card" :data-restaurant-id="restaurant.id">
    <div class="card__top">
      <h3 class="card__title tp-wrap" data-testid="restaurant-name-text">{{ restaurant.name }}</h3>
      <button
        type="button"
        class="star"
        :aria-pressed="restaurant.favoritedByMe"
        :aria-label="t('restaurants.favoriteLabel', { name: restaurant.name })"
        :disabled="busy"
        data-testid="favorite"
        @click="emit('favorite')"
      >
        <span aria-hidden="true">{{ restaurant.favoritedByMe ? '★' : '☆' }}</span>
        <span class="star__count" data-testid="favorite-count">{{ restaurant.favoriteCount }}</span>
      </button>
    </div>
    <p class="tp-row meta">
      <StatusBadge v-if="restaurant.cuisine" data-testid="restaurant-cuisine-text">{{ restaurant.cuisine }}</StatusBadge>
      <StatusBadge v-if="restaurant.city" data-testid="restaurant-city-text">{{ restaurant.city }}</StatusBadge>
      <span v-if="price" class="price" :aria-label="t('restaurants.priceLabel', { level: restaurant.priceLevel })" data-testid="restaurant-price">{{ price }}</span>
      <StatusBadge v-if="restaurant.status === 'Visited'" tone="success" data-testid="restaurant-visited-badge">{{ t('restaurants.status.Visited') }}</StatusBadge>
    </p>
    <p v-if="restaurant.status === 'Visited'" class="visited" data-testid="restaurant-visited">
      <template v-if="visitedText">{{ t('restaurants.visitedOn', { date: visitedText }) }}</template>
      <template v-if="restaurant.rating"> · <span :aria-label="t('restaurants.ratingLabel', { rating: restaurant.rating })" data-testid="restaurant-rating"><span aria-hidden="true">{{ ratingText(restaurant.rating) }}</span><span class="visually-hidden">{{ t('restaurants.ratingLabel', { rating: restaurant.rating }) }}</span></span></template>
    </p>
    <p v-if="restaurant.notes" class="notes tp-wrap">{{ restaurant.notes }}</p>
    <a v-if="link" :href="link" target="_blank" rel="noopener noreferrer" class="link">{{ t('trips.itinerary.openLink', { host: hostOf(link) }) }}<span class="visually-hidden"> {{ t('trips.itinerary.newTab') }}</span></a>

    <div class="tp-row actions">
      <BaseButton v-if="restaurant.status === 'Wishlist'" variant="secondary" :aria-label="t('restaurants.visitLabel', { name: restaurant.name })" data-testid="mark-visited" @click="emit('visit')">{{ t('restaurants.markVisited') }}</BaseButton>
      <BaseButton v-else variant="ghost" :aria-label="t('restaurants.editVisitLabel', { name: restaurant.name })" data-testid="edit-visit" @click="emit('visit')">{{ t('restaurants.editVisit') }}</BaseButton>
      <template v-if="canManage">
        <BaseButton variant="ghost" :aria-label="t('trips.itinerary.editLabel', { item: restaurant.name })" data-testid="edit-restaurant" @click="emit('edit')">{{ t('common.edit') }}</BaseButton>
        <BaseButton v-if="!confirming" variant="ghost" :aria-label="t('trips.itinerary.deleteLabel', { item: restaurant.name })" data-testid="delete-restaurant" @click="confirming = true">{{ t('common.delete') }}</BaseButton>
        <template v-else>
          <BaseButton variant="secondary" :aria-label="t('trips.itinerary.confirmDeleteLabel', { item: restaurant.name })" data-testid="confirm-delete-restaurant" @click="confirmRemove">{{ t('trips.itinerary.confirmDelete') }}</BaseButton>
          <BaseButton variant="ghost" @click="confirming = false">{{ t('common.cancel') }}</BaseButton>
        </template>
      </template>
    </div>
  </article>
</template>

<style scoped>
.card { display: grid; gap: var(--space-2); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-lg); min-width: 0; }
.card--highlight { border-color: var(--accent); box-shadow: 0 0 0 2px var(--accent); }
.card__top { display: flex; align-items: flex-start; justify-content: space-between; gap: var(--space-2); }
.card__title { margin: 0; font-size: 1.1rem; padding-top: var(--space-2); }
.star {
  flex: none;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: var(--space-1);
  min-height: 44px;
  min-width: 44px;
  padding: 0 var(--space-3);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
  background: var(--surface);
  color: var(--text);
  font: inherit;
  font-size: 1.2rem;
  cursor: pointer;
}
.star[aria-pressed='true'] { color: var(--accent); border-color: var(--accent); }
.star__count { font-size: 0.9rem; color: var(--text-muted); }
.meta { margin: 0; }
.price { font-weight: 700; letter-spacing: 0.05em; }
.visited { margin: 0; color: var(--text-muted); }
.notes { margin: 0; color: var(--text-muted); white-space: pre-line; }
.link { display: inline-flex; align-items: center; min-height: 44px; overflow-wrap: anywhere; }
.actions { gap: var(--space-1); }
</style>
