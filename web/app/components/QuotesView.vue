<script setup lang="ts">
import type { Quote, QuoteFilters } from '~/utils/quotes'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{ spaceId: string }>()

const { t } = useI18n()
const quotesApi = useQuotesApi(props.spaceId)

const members = ref<SpaceMember[]>([])
const items = ref<Quote[]>([])
const nextCursor = ref<string | null>(null)
const loading = ref(true)
const loadingMore = ref(false)
const failed = ref(false)
const moreFailed = ref(false)
const actionError = ref('')

const searchInput = ref('')
const searchApplied = ref('')
const attributedTo = ref('')
const favorites = ref(false)

const status = computed(() => searchStatus(searchInput.value))
const filters = computed<QuoteFilters>(() => ({ search: searchApplied.value, attributedTo: attributedTo.value, favorites: favorites.value }))
const filtered = computed(() => hasActiveFilters(filters.value) || status.value !== 'empty')

let debounce: ReturnType<typeof setTimeout> | undefined
watch(searchInput, (value) => {
  clearTimeout(debounce)
  debounce = setTimeout(() => {
    searchApplied.value = value
  }, searchDebounceMs)
})
onBeforeUnmount(() => clearTimeout(debounce))

let sequence = 0

async function load() {
  const token = ++sequence
  loading.value = true
  failed.value = false
  moreFailed.value = false
  try {
    const page = await quotesApi.list(filters.value, null)
    if (token !== sequence) return
    items.value = mergePage([], page.items, (item) => item.id)
    nextCursor.value = page.nextCursor
  }
  catch {
    if (token === sequence) failed.value = true
  }
  finally {
    if (token === sequence) loading.value = false
  }
}

async function loadMore() {
  if (loadingMore.value || loading.value || nextCursor.value === null) return
  const token = sequence
  loadingMore.value = true
  moreFailed.value = false
  try {
    const page = await quotesApi.list(filters.value, nextCursor.value)
    if (token !== sequence) return
    items.value = mergePage(items.value, page.items, (item) => item.id)
    nextCursor.value = page.nextCursor
  }
  catch {
    if (token === sequence) moreFailed.value = true
  }
  finally {
    loadingMore.value = false
  }
}

watch(() => `${effectiveSearch(searchApplied.value) ?? ''}|${attributedTo.value}|${favorites.value}`, () => {
  void load()
})

function replaceItem(quote: Quote) {
  items.value = items.value.map((item) => (item.id === quote.id ? quote : item))
  if (random.value?.id === quote.id) random.value = quote
}

/* ---------- random ---------- */

const random = ref<Quote | null>(null)
const randomState = ref<'loading' | 'ready' | 'failed'>('loading')
const shuffling = ref(false)

async function shuffle() {
  if (shuffling.value) return
  shuffling.value = true
  try {
    random.value = await quotesApi.random()
    randomState.value = 'ready'
  }
  catch {
    randomState.value = 'failed'
  }
  finally {
    shuffling.value = false
  }
}

/* ---------- favorite ---------- */

async function toggleFavorite(quote: Quote) {
  actionError.value = ''
  const on = !quote.favoritedByMe
  replaceItem(applyFavorite(quote, on))
  try {
    if (on) await quotesApi.favorite(quote.id)
    else await quotesApi.unfavorite(quote.id)
  }
  catch {
    const current = items.value.find((item) => item.id === quote.id)
    if (current) replaceItem(applyFavorite(current, !on))
    actionError.value = t('quotes.errors.favoriteFailed')
  }
}

/* ---------- add, edit, delete ---------- */

const formOpen = ref(false)
const editing = ref<Quote | null>(null)

function openCreate() {
  editing.value = null
  formOpen.value = true
}

function openEdit(quote: Quote) {
  editing.value = quote
  formOpen.value = true
}

function onSaved(quote: Quote) {
  if (items.value.some((item) => item.id === quote.id)) replaceItem(quote)
  else void load()
  if (randomState.value === 'ready' && random.value === null) void shuffle()
}

const removing = ref<Quote | null>(null)
const removeOpen = computed({
  get: () => removing.value !== null,
  set: (value: boolean) => {
    if (!value) removing.value = null
  },
})
const removeBusy = ref(false)
const removeError = ref('')

function askRemove(quote: Quote) {
  removeError.value = ''
  removing.value = quote
}

async function confirmRemove() {
  const quote = removing.value
  if (!quote || removeBusy.value) return
  removeBusy.value = true
  removeError.value = ''
  try {
    await quotesApi.remove(quote.id)
    items.value = items.value.filter((item) => item.id !== quote.id)
    removing.value = null
    if (random.value?.id === quote.id) void shuffle()
    if (!items.value.length && nextCursor.value) void load()
  }
  catch (caught) {
    if (toApiError(caught).status === 404) {
      items.value = items.value.filter((item) => item.id !== quote.id)
      removing.value = null
    }
    else removeError.value = t('quotes.deleteFailed')
  }
  finally {
    removeBusy.value = false
  }
}

function clearFilters() {
  searchInput.value = ''
  searchApplied.value = ''
  attributedTo.value = ''
  favorites.value = false
}

onMounted(async () => {
  void load()
  void shuffle()
  try {
    members.value = await quotesApi.members()
  }
  catch {
    members.value = []
  }
})
</script>

<template>
  <div class="quotes">
    <div class="head">
      <h2>{{ t('nav.quotes') }}</h2>
      <BaseButton data-testid="add-quote" @click="openCreate">{{ t('quotes.add') }}</BaseButton>
    </div>

    <BaseCard class="random" data-testid="random-card">
      <div class="random__head">
        <h3>{{ t('quotes.randomTitle') }}</h3>
        <BaseButton variant="secondary" :loading="shuffling" :aria-label="t('quotes.shuffleLabel')" data-testid="shuffle" @click="shuffle">{{ t('quotes.shuffle') }}</BaseButton>
      </div>
      <div aria-live="polite">
        <QuoteCard v-if="random" :quote="random" compact />
        <p v-else-if="randomState === 'loading'" class="muted">{{ t('states.loading') }}</p>
        <p v-else-if="randomState === 'failed'" class="muted" role="alert" data-testid="random-failed">{{ t('quotes.randomFailed') }}</p>
        <p v-else class="muted" data-testid="random-empty">{{ t('quotes.randomEmpty') }}</p>
      </div>
    </BaseCard>

    <BaseCard>
      <div class="filters" role="search" :aria-label="t('quotes.filtersLabel')">
        <div class="field filters__search">
          <label for="quote-search" class="field__label">{{ t('quotes.search') }}</label>
          <input id="quote-search" v-model="searchInput" class="field__input" type="search" autocomplete="off" aria-describedby="quote-search-hint" data-testid="quote-search">
          <p id="quote-search-hint" class="field__hint" :class="{ 'field__hint--active': status === 'short' }" data-testid="search-hint">{{ t('quotes.searchHint', { min: minSearchLength }) }}</p>
        </div>
        <div class="field">
          <label for="quote-filter-who" class="field__label">{{ t('quotes.filterWho') }}</label>
          <select id="quote-filter-who" v-model="attributedTo" class="field__input" data-testid="filter-who">
            <option value="">{{ t('quotes.filterEveryone') }}</option>
            <option v-for="member in members" :key="member.userId" :value="member.userId">{{ member.displayName }}</option>
          </select>
        </div>
        <button type="button" class="toggle" :aria-pressed="favorites" data-testid="filter-favorites" @click="favorites = !favorites">{{ t('quotes.favoritesOnly') }}</button>
      </div>
    </BaseCard>

    <p v-if="actionError" class="error" role="alert" data-testid="quote-error">{{ actionError }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!items.length && filtered" data-testid="quotes-no-results">
      <EmptyState :title="t('quotes.noResultsTitle')" :hint="t('quotes.noResultsHint')">
        <BaseButton variant="secondary" data-testid="clear-filters" @click="clearFilters">{{ t('quotes.clearFilters') }}</BaseButton>
      </EmptyState>
    </BaseCard>
    <BaseCard v-else-if="!items.length" data-testid="quotes-empty">
      <EmptyState :title="t('quotes.emptyTitle')" :hint="t('quotes.emptyHint')" />
    </BaseCard>
    <template v-else>
      <ul class="cards" data-testid="quote-list">
        <li v-for="quote in items" :key="quote.id">
          <QuoteCard :quote="quote" @favorite="toggleFavorite" @edit="openEdit" @remove="askRemove" />
        </li>
      </ul>
      <div v-if="nextCursor" class="more">
        <BaseButton variant="secondary" :loading="loadingMore" data-testid="load-more" @click="loadMore">
          {{ loadingMore ? t('quotes.loadingMore') : t('quotes.loadMore') }}
        </BaseButton>
        <p v-if="moreFailed" class="error" role="alert">{{ t('quotes.loadMoreFailed') }}</p>
      </div>
    </template>

    <QuoteFormDialog v-model="formOpen" :space-id="spaceId" :members="members" :quote="editing" @saved="onSaved" />

    <BaseDialog v-model="removeOpen" :title="t('quotes.deleteTitle')">
      <p>{{ t('quotes.deleteHint') }}</p>
      <p v-if="removing" class="excerpt">{{ removing.text }}</p>
      <p v-if="removeError" class="error" role="alert" data-testid="delete-failed">{{ removeError }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="cancel-delete" @click="removing = null">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="removeBusy" data-testid="confirm-delete" @click="confirmRemove">{{ t('quotes.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.quotes { display: grid; gap: var(--space-4); }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
.random__head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); margin-bottom: var(--space-3); }
.random__head h3 { margin: 0; }
.muted { margin: 0; color: var(--text-muted); }
.filters { display: grid; gap: var(--space-3); }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; min-width: 0; width: 100%; }
.field__hint { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.field__hint--active { color: var(--warning); font-weight: 600; }
.toggle { min-height: 44px; padding: 0 var(--space-4); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; cursor: pointer; justify-self: start; }
.toggle[aria-pressed='true'] { background: var(--accent); color: var(--accent-contrast); border-color: var(--accent); font-weight: 700; }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
@media (min-width: 900px) {
  .cards { grid-template-columns: repeat(2, minmax(0, 1fr)); align-items: start; }
}
@media (min-width: 640px) {
  .filters { grid-template-columns: minmax(0, 2fr) minmax(0, 1fr) auto; align-items: start; }
  .toggle { margin-top: 26px; }
}
.more { display: grid; justify-items: center; gap: var(--space-2); }
.error { margin: 0; color: var(--danger); }
.excerpt { margin: 0; padding: var(--space-3); background: var(--surface-2); border-radius: var(--radius-md); overflow-wrap: anywhere; max-width: 400px; }
</style>
