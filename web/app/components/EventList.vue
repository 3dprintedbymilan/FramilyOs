<script setup lang="ts">
import type { EventItem } from '~/utils/events'

const props = defineProps<{ spaceId: string }>()

const { t } = useI18n()
const eventsApi = useEventsApi(props.spaceId)

const filters = ['upcoming', 'past'] as const
type Filter = (typeof filters)[number]
const filter = ref<Filter>('upcoming')
let pastCutoff = new Date().toISOString()

const list = usePagedList<EventItem>(
  (cursor) => filter.value === 'past'
    ? eventsApi.list({ cursor, to: pastCutoff, order: 'desc' })
    : eventsApi.list({ cursor }),
  (item) => item.id,
)

function choose(next: Filter) {
  if (filter.value === next) return
  filter.value = next
  pastCutoff = new Date().toISOString()
  void list.load()
}

onMounted(() => {
  void list.load()
})
</script>

<template>
  <div class="list">
    <div class="filter" role="group" :aria-label="t('events.filterLabel')">
      <button
        v-for="option in filters"
        :key="option"
        type="button"
        class="filter__btn"
        :aria-pressed="filter === option"
        :data-testid="`filter-${option}`"
        @click="choose(option)"
      >
        {{ t(`events.filter.${option}`) }}
      </button>
    </div>

    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length" data-testid="events-empty">
      <EmptyState
        :title="filter === 'past' ? t('events.emptyPastTitle') : t('events.emptyUpcomingTitle')"
        :hint="filter === 'past' ? t('events.emptyPastHint') : t('events.emptyUpcomingHint')"
      />
    </BaseCard>
    <template v-else>
      <ul class="cards" data-testid="event-list">
        <li v-for="event in list.items.value" :key="event.id"><EventCard :event="event" /></li>
      </ul>
      <div v-if="list.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t('events.loadingMore') : t('events.loadMore') }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="more__error" role="alert">{{ t('events.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.list { display: grid; gap: var(--space-4); }
.filter { display: inline-flex; justify-self: start; border: 1px solid var(--border); border-radius: var(--radius-md); overflow: hidden; }
.filter__btn {
  min-height: 44px;
  padding: 0 var(--space-4);
  border: 0;
  background: var(--surface);
  color: var(--text-muted);
  font: inherit;
  cursor: pointer;
}
.filter__btn[aria-pressed='true'] { background: var(--surface-2); color: var(--accent); font-weight: 700; }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
@media (min-width: 900px) {
  .cards { grid-template-columns: repeat(2, minmax(0, 1fr)); }
}
.more { display: grid; justify-items: center; gap: var(--space-2); }
.more__error { margin: 0; color: var(--danger); }
</style>
