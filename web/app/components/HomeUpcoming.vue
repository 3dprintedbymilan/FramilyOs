<script setup lang="ts">
import type { UpcomingItem } from '~/utils/events'

const { t, localeProperties } = useI18n()
const upcomingApi = useUpcomingEventsApi()
const items = ref<UpcomingItem[]>([])
const locale = computed(() => localeProperties.value.language ?? 'en')

onMounted(async () => {
  try {
    items.value = await upcomingApi.upcoming(5)
  }
  catch {
    items.value = []
  }
})
</script>

<template>
  <BaseCard v-if="items.length" class="upcoming" data-testid="home-upcoming">
    <h2>{{ t('events.homeTitle') }}</h2>
    <ul class="list">
      <li v-for="item in items" :key="item.event.id">
        <NuxtLink :to="`/spaces/${item.event.spaceId}/events/${item.event.id}`" class="row" data-testid="home-upcoming-item">
          <span class="row__title">{{ item.event.title }}</span>
          <span class="row__meta">
            <time :datetime="item.event.startsAt">{{ formatEventWhen(item.event, locale).text }}</time>
            · {{ t('events.homeIn', { space: item.spaceName }) }}
          </span>
        </NuxtLink>
      </li>
    </ul>
  </BaseCard>
</template>

<style scoped>
.upcoming h2 { font-size: 1.15rem; }
.list { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-2); }
.row {
  display: grid;
  gap: 2px;
  min-height: 44px;
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  background: var(--surface-2);
  color: var(--text);
  text-decoration: none;
}
.row__title { font-weight: 700; overflow-wrap: anywhere; }
.row__meta { color: var(--text-muted); font-size: 0.9rem; overflow-wrap: anywhere; }
@media (hover: hover) {
  .row:hover { outline: 1px solid var(--accent); }
}
</style>
