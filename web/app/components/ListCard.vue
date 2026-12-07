<script setup lang="ts">
import type { ListSummary } from '~/utils/lists'
import { isWishlist } from '~/utils/lists'

defineProps<{ list: ListSummary }>()
const { t } = useI18n()
</script>

<template>
  <article class="card" data-testid="list-card" :data-list-id="list.id">
    <h3 class="card__title">
      <NuxtLink :to="`/spaces/${list.spaceId}/lists/${list.id}`" class="card__link" data-testid="list-link">{{ list.title }}</NuxtLink>
    </h3>
    <p v-if="list.description" class="card__description">{{ list.description }}</p>
    <p class="card__meta">
      <StatusBadge>{{ t(`lists.kinds.${list.kind}`) }}</StatusBadge>
      <StatusBadge v-if="list.archivedAt" tone="warning">{{ t('lists.archivedBadge') }}</StatusBadge>
    </p>
    <ListProgress :done="list.doneCount" :total="list.itemCount" :wishlist="isWishlist(list.kind)" />
  </article>
</template>

<style scoped>
.card { display: grid; gap: var(--space-2); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-lg); box-shadow: var(--shadow); min-width: 0; }
.card__title { margin: 0; font-size: 1.1rem; overflow-wrap: anywhere; }
.card__link { display: inline-flex; align-items: center; min-height: 44px; color: var(--text); text-decoration: none; }
@media (hover: hover) {
  .card__link:hover { text-decoration: underline; }
}
.card__description { margin: 0; color: var(--text-muted); overflow-wrap: anywhere; }
.card__meta { margin: 0; display: flex; flex-wrap: wrap; gap: var(--space-2); }
</style>
