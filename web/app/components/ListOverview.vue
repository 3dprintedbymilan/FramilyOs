<script setup lang="ts">
import type { ListKind, ListSummary } from '~/utils/lists'
import { groupByKind, listKinds, normalizeKind } from '~/utils/lists'

const props = defineProps<{ spaceId: string }>()

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const listsApi = useListsApi(props.spaceId)

const kind = computed<ListKind | null>(() => normalizeKind(route.query.kind))
const archived = computed(() => route.query.archived === '1')

const paged = usePagedList<ListSummary>(
  (cursor) => listsApi.list({ kind: kind.value, archived: archived.value, cursor }),
  (item) => item.id,
)

function setQuery(next: { kind?: ListKind | null, archived?: boolean }) {
  const query: Record<string, string> = {}
  const nextKind = next.kind === undefined ? kind.value : next.kind
  const nextArchived = next.archived === undefined ? archived.value : next.archived
  if (nextKind) query.kind = nextKind
  if (nextArchived) query.archived = '1'
  void router.replace({ query })
}

watch([kind, archived], () => {
  void paged.load()
})
onMounted(() => {
  void paged.load()
})

const groups = computed(() => (kind.value ? [{ kind: kind.value, lists: paged.items.value }] : groupByKind(paged.items.value)))
const chips = computed(() => [null, ...listKinds] as (ListKind | null)[])
</script>

<template>
  <div class="overview">
    <div class="head">
      <h2>{{ t('nav.lists') }}</h2>
      <NuxtLink :to="`/spaces/${spaceId}/lists/new`" class="new" data-testid="new-list">{{ t('lists.new') }}</NuxtLink>
    </div>

    <div class="chips" role="group" :aria-label="t('lists.filterLabel')">
      <button
        v-for="chip in chips"
        :key="chip ?? 'all'"
        type="button"
        class="chip"
        :aria-pressed="kind === chip"
        :data-testid="`chip-${chip ?? 'all'}`"
        @click="setQuery({ kind: chip })"
      >
        {{ chip ? t(`lists.kinds.${chip}`) : t('lists.allKinds') }}
      </button>
    </div>

    <label class="toggle">
      <input type="checkbox" class="toggle__box" :checked="archived" data-testid="archived-toggle" @change="setQuery({ archived: ($event.target as HTMLInputElement).checked })">
      <span>{{ t('lists.showArchived') }}</span>
    </label>

    <LoadingState v-if="paged.loading.value" />
    <BaseCard v-else-if="paged.failed.value"><ErrorState :message="t('lists.loadFailed')" @retry="paged.load" /></BaseCard>
    <BaseCard v-else-if="!paged.items.value.length" data-testid="lists-empty">
      <EmptyState :title="t(archived ? 'lists.empty.archivedTitle' : kind ? 'lists.empty.filteredTitle' : 'lists.empty.title')" :hint="t(archived ? 'lists.empty.archivedHint' : kind ? 'lists.empty.filteredHint' : 'lists.empty.hint')" />
    </BaseCard>
    <template v-else>
      <section v-for="group in groups" :key="group.kind" class="group" :aria-labelledby="`group-${group.kind}`" data-testid="list-group">
        <h3 :id="`group-${group.kind}`" class="group__title">{{ t(`lists.kindPlural.${group.kind}`) }}</h3>
        <ul class="cards">
          <li v-for="list in group.lists" :key="list.id"><ListCard :list="list" /></li>
        </ul>
      </section>
      <div v-if="paged.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="paged.loadingMore.value" data-testid="load-more" @click="paged.loadMore">
          {{ paged.loadingMore.value ? t('lists.loadingMore') : t('lists.loadMore') }}
        </BaseButton>
        <p v-if="paged.moreFailed.value" class="more__error" role="alert">{{ t('lists.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.overview { display: grid; gap: var(--space-4); }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
.new {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  background: var(--accent);
  color: var(--accent-contrast);
  font-weight: 600;
  text-decoration: none;
}
.chips { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.chip {
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: 999px;
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--text);
  font: inherit;
  cursor: pointer;
}
.chip[aria-pressed='true'] { background: var(--accent); color: var(--accent-contrast); border-color: var(--accent); font-weight: 700; }
.toggle { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; cursor: pointer; }
.toggle__box { width: 24px; height: 24px; accent-color: var(--accent); flex: none; margin: 0; }
.group { display: grid; gap: var(--space-3); }
.group__title { margin: 0; font-size: 1rem; color: var(--text-muted); }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); }
@media (min-width: 900px) {
  .cards { grid-template-columns: repeat(2, minmax(0, 1fr)); align-items: start; }
}
.more { display: grid; justify-items: center; gap: var(--space-2); }
.more__error { margin: 0; color: var(--danger); }
</style>
