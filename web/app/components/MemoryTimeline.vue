<script setup lang="ts">
import type { Media } from '~/utils/memories'

const props = defineProps<{
  spaceId: string
  albumId?: string
  flat?: boolean
  coverable?: boolean
  emptyTitle?: string
  emptyHint?: string
}>()
const emit = defineEmits<{ changed: [], 'set-cover': [media: Media] }>()

const { t } = useI18n()
const locale = useDateLocale()
const api = useMemoriesApi(props.spaceId)
const { items, loading, loadingMore, failed, moreFailed, hasMore, load, loadMore, replace, remove } = usePagedList<Media>(
  (cursor) => api.listMedia({ albumId: props.albumId, limit: timelinePageSize }, cursor),
  (media) => media.id,
)
const viewerIndex = ref<number | null>(null)
const groups = computed(() => (props.flat ? [] : groupByMonth(items.value, locale.value)))

onMounted(() => {
  void load()
})

function open(media: Media) {
  viewerIndex.value = items.value.findIndex((item) => item.id === media.id)
}

function onUpdated(media: Media) {
  if (props.albumId && media.albumId !== props.albumId) {
    remove(media.id)
  }
  else {
    replace(media)
    items.value = [...items.value].sort((a, b) => b.takenAt.localeCompare(a.takenAt))
    const next = items.value.findIndex((item) => item.id === media.id)
    if (viewerIndex.value !== null && next >= 0) viewerIndex.value = next
  }
  emit('changed')
}

function onDeleted(id: string) {
  remove(id)
  emit('changed')
}

defineExpose({ reload: load })
</script>

<template>
  <div class="timeline">
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!items.length" data-testid="memories-empty">
      <EmptyState :title="emptyTitle ?? t('memories.timeline.emptyTitle')" :hint="emptyHint ?? t('memories.timeline.emptyHint')" />
    </BaseCard>
    <template v-else>
      <template v-if="!flat">
        <section v-for="group in groups" :key="group.key" class="month" :aria-labelledby="`month-${group.key}`" data-testid="month-group">
          <h3 :id="`month-${group.key}`" class="month__title" data-testid="month-heading">{{ group.label }}</h3>
          <MemoryMasonry :items="group.items" @open="open" />
        </section>
      </template>
      <MemoryMasonry v-else :items="items" @open="open" />
      <div v-if="hasMore" class="timeline__more">
        <BaseButton variant="secondary" :loading="loadingMore" data-testid="load-more" @click="loadMore">
          {{ loadingMore ? t('memories.timeline.loadingMore') : t('memories.timeline.loadMore') }}
        </BaseButton>
        <p v-if="moreFailed" class="timeline__error" role="alert">{{ t('memories.timeline.loadMoreFailed') }}</p>
      </div>
    </template>
    <MemoryViewer
      v-model="viewerIndex"
      :space-id="spaceId"
      :items="items"
      :coverable="coverable"
      @updated="onUpdated"
      @deleted="onDeleted"
      @set-cover="emit('set-cover', $event)"
      @near-end="loadMore"
    />
  </div>
</template>

<style scoped>
.timeline { display: grid; gap: var(--space-5); }
.month { display: grid; gap: var(--space-3); }
.month__title { margin: 0; font-size: 1.1rem; color: var(--text-muted); }
.timeline__more { display: grid; justify-items: center; gap: var(--space-2); }
.timeline__error { margin: 0; color: var(--danger); }
</style>
