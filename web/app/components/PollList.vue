<script setup lang="ts">
import type { Poll, PollStatus } from '~/utils/polls'

const props = defineProps<{ spaceId: string, status: PollStatus }>()

const { t } = useI18n()
const pollsApi = usePollsApi(props.spaceId)
const list = usePagedList<Poll>((cursor) => pollsApi.list(props.status, cursor), (item) => item.id)

onMounted(() => {
  void list.load()
})
</script>

<template>
  <div class="list">
    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length" data-testid="polls-empty">
      <EmptyState :title="t(`polls.empty.${status}Title`)" :hint="t(`polls.empty.${status}Hint`)" />
    </BaseCard>
    <template v-else>
      <ul class="cards" data-testid="poll-list">
        <li v-for="poll in list.items.value" :key="poll.id"><PollCard :poll="poll" /></li>
      </ul>
      <div v-if="list.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t('polls.loadingMore') : t('polls.loadMore') }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="more__error" role="alert">{{ t('polls.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.list { display: grid; gap: var(--space-4); }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); }
@media (min-width: 900px) {
  .cards { grid-template-columns: repeat(2, minmax(0, 1fr)); align-items: start; }
}
.more { display: grid; justify-items: center; gap: var(--space-2); }
.more__error { margin: 0; color: var(--danger); }
</style>
