<script setup lang="ts">
import type { Album } from '~/utils/memories'

const props = defineProps<{ spaceId: string }>()
const { t } = useI18n()
const api = useMemoriesApi(props.spaceId)
const { items, loading, loadingMore, failed, moreFailed, hasMore, load, loadMore } = usePagedList<Album>(
  (cursor) => api.listAlbums(cursor, 20),
  (album) => album.id,
)
const creating = ref(false)

onMounted(() => {
  void load()
})

async function onCreated(album: Album) {
  await navigateTo(`/spaces/${props.spaceId}/memories/albums/${album.id}`)
}
</script>

<template>
  <div class="albums">
    <div class="albums__bar">
      <BaseButton data-testid="new-album" @click="creating = true">{{ t('memories.albums.new') }}</BaseButton>
    </div>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!items.length" data-testid="albums-empty">
      <EmptyState :title="t('memories.albums.emptyTitle')" :hint="t('memories.albums.emptyHint')" />
    </BaseCard>
    <template v-else>
      <ul class="albums__grid" :aria-label="t('memories.albums.label')" data-testid="album-grid">
        <li v-for="album in items" :key="album.id">
          <NuxtLink :to="`/spaces/${spaceId}/memories/albums/${album.id}`" class="album" data-testid="album-card" :aria-label="t('memories.albums.open', { title: album.title })">
            <img v-if="album.coverUrl" class="album__cover" :src="album.coverUrl" alt="" loading="lazy" decoding="async">
            <span v-else class="album__placeholder" aria-hidden="true" />
            <span class="album__title">{{ album.title }}</span>
            <span class="album__count">{{ t('memories.albums.count', album.mediaCount) }}</span>
          </NuxtLink>
        </li>
      </ul>
      <div v-if="hasMore" class="albums__more">
        <BaseButton variant="secondary" :loading="loadingMore" data-testid="load-more" @click="loadMore">
          {{ loadingMore ? t('memories.timeline.loadingMore') : t('memories.timeline.loadMore') }}
        </BaseButton>
        <p v-if="moreFailed" class="albums__error" role="alert">{{ t('memories.albums.loadMoreFailed') }}</p>
      </div>
    </template>

    <AlbumFormDialog v-model="creating" :space-id="spaceId" @saved="onCreated" />
  </div>
</template>

<style scoped>
.albums { display: grid; gap: var(--space-4); }
.albums__bar { display: flex; justify-content: flex-end; }
.albums__grid {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: var(--space-3);
  align-items: start;
  grid-template-columns: repeat(2, minmax(0, 1fr));
}
@media (min-width: 640px) {
  .albums__grid { grid-template-columns: repeat(3, minmax(0, 1fr)); }
}
@media (min-width: 1024px) {
  .albums__grid { grid-template-columns: repeat(4, minmax(0, 1fr)); }
}
.album {
  display: grid;
  gap: var(--space-1);
  min-height: 44px;
  color: var(--text);
  text-decoration: none;
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
  overflow: hidden;
}
.album__cover { display: block; width: 100%; height: auto; object-fit: contain; background: var(--surface-2); }
.album__placeholder { display: block; width: 100%; aspect-ratio: 4 / 3; background: var(--surface-2); }
.album__title { padding: var(--space-2) var(--space-3) 0; font-weight: 700; overflow-wrap: anywhere; }
.album__count { padding: 0 var(--space-3) var(--space-3); color: var(--text-muted); font-size: 0.85rem; }
.albums__more { display: grid; justify-items: center; gap: var(--space-2); }
.albums__error { margin: 0; color: var(--danger); }
</style>
