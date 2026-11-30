<script setup lang="ts">
import type { Post } from '~/utils/feed'
import type { SpaceRole } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, role: SpaceRole }>()
const { t } = useI18n()
const feedApi = useFeedApi(props.spaceId)
const list = usePagedList<Post>((cursor) => feedApi.listPosts(cursor), (post) => post.id)

onMounted(() => {
  void list.load()
})
</script>

<template>
  <div class="timeline">
    <FeedComposer :space-id="spaceId" @created="list.prepend" />

    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length" data-testid="feed-empty">
      <EmptyState :title="t('feed.list.emptyTitle')" :hint="t('feed.list.emptyHint')" />
    </BaseCard>
    <template v-else>
      <ul class="timeline__list" :aria-label="t('feed.list.label')">
        <li v-for="post in list.items.value" :key="post.id">
          <FeedPostCard :post="post" :role="role" @update="list.replace" @removed="list.remove" />
        </li>
      </ul>
      <div v-if="list.hasMore.value" class="timeline__more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t('feed.list.loadingMore') : t('feed.list.loadMore') }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="timeline__error" role="alert">{{ t('feed.list.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.timeline { display: grid; gap: var(--space-4); max-width: 720px; }
.timeline__list { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); }
.timeline__more { display: grid; justify-items: center; gap: var(--space-2); }
.timeline__error { margin: 0; color: var(--danger); }
</style>
