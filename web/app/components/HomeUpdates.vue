<script setup lang="ts">
import type { UpdateItem } from '~/utils/feed'

const { t, locale } = useI18n()
const updatesApi = useUpdatesApi()
const list = usePagedList<UpdateItem>((cursor) => updatesApi.listUpdates(cursor), (item) => item.post.id)

onMounted(() => {
  void list.load()
})
</script>

<template>
  <div class="updates">
    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length">
      <EmptyState :title="t('home.updatesEmptyTitle')" :hint="t('home.updatesEmptyHint')" />
    </BaseCard>
    <template v-else>
      <ul class="updates__list">
        <li v-for="item in list.items.value" :key="item.post.id" class="update" data-testid="update-card">
          <MemberAvatar :name="item.post.author.displayName" />
          <div class="update__main">
            <p class="update__head">
              <strong>{{ item.post.author.displayName }}</strong>
              <NuxtLink :to="`/spaces/${item.post.spaceId}/feed`" class="update__space" :aria-label="t('feed.updates.openSpaceFeed', { space: item.spaceName })">
                {{ t('feed.updates.inSpace', { space: item.spaceName }) }}
              </NuxtLink>
              <time :datetime="item.post.createdAt">{{ relativeTime(item.post.createdAt, new Date(), locale) }}</time>
            </p>
            <p v-if="item.post.text" class="update__text">{{ excerpt(item.post.text) }}</p>
            <p class="update__counts">
              <span v-if="item.post.reactions.length" aria-hidden="true">
                {{ item.post.reactions.slice(0, 3).map((reaction) => reaction.emoji).join('') }}
                {{ item.post.reactions.reduce((sum, reaction) => sum + reaction.count, 0) }}
              </span>
              <span v-if="item.post.commentCount">{{ t('feed.comments.toggle', item.post.commentCount) }}</span>
            </p>
          </div>
          <div v-if="item.post.images.length" class="update__thumb">
            <img :src="item.post.images[0]!.url" alt="" loading="lazy">
            <span v-if="item.post.images.length > 1" class="update__more">{{ t('feed.updates.moreImages', { n: item.post.images.length - 1 }) }}</span>
          </div>
        </li>
      </ul>
      <div v-if="list.hasMore.value" class="updates__more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t('feed.list.loadingMore') : t('feed.list.loadMore') }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="updates__error" role="alert">{{ t('feed.list.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.updates { display: grid; gap: var(--space-4); max-width: 720px; }
.updates__list { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.update {
  display: flex;
  gap: var(--space-3);
  align-items: flex-start;
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  padding: var(--space-4);
}
.update__main { display: grid; gap: var(--space-1); min-width: 0; flex: 1; }
.update__head { margin: 0; display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: baseline; }
.update__head time { color: var(--text-muted); font-size: 0.85rem; }
.update__space { color: var(--accent); }
.update__text { margin: 0; overflow-wrap: anywhere; }
.update__counts { margin: 0; display: flex; gap: var(--space-3); color: var(--text-muted); font-size: 0.85rem; }
.update__thumb { position: relative; flex: none; }
.update__thumb img { display: block; width: 72px; height: 72px; object-fit: cover; border-radius: var(--radius-sm); background: var(--surface-2); }
.update__more {
  position: absolute;
  right: 4px;
  bottom: 4px;
  padding: 0 6px;
  border-radius: 999px;
  background: rgb(10 6 18 / 75%);
  color: #fff;
  font-size: 0.75rem;
}
.updates__more { display: grid; justify-items: center; gap: var(--space-2); }
.updates__error { margin: 0; color: var(--danger); }
</style>
