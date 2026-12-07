<script setup lang="ts">
import { formatDateKey } from '~/utils/calendar'
import type { TimelineEntry, TimelineRow } from '~/utils/couple'
import { coupleErrorKey, groupByYear, normalizeTimeline, sortTimeline } from '~/utils/couple'
import type { Media } from '~/utils/memories'

const props = defineProps<{ spaceId: string, archived: boolean }>()

const { t, locale } = useAuthorText()
const coupleApi = useCoupleApi(props.spaceId)
const memoriesApi = useMemoriesApi(props.spaceId)

const rows = ref<TimelineRow[]>([])
const nextCursor = ref<string | null>(null)
const loading = ref(true)
const failed = ref(false)
const loadingMore = ref(false)
const moreFailed = ref(false)
const actionError = ref('')

const media = ref<Media[]>([])
const mediaFailed = ref(false)
const thumbs = computed(() => new Map(media.value.map((item) => [item.id, item.thumbnailUrl ?? item.url])))

const editing = ref<TimelineEntry | null>(null)
const adding = ref(false)
const formOpen = computed(() => adding.value || !!editing.value)

function merge(existing: TimelineRow[], incoming: TimelineRow[]): TimelineRow[] {
  const byId = new Map(existing.map((row) => [row.id, row]))
  for (const row of incoming) byId.set(row.id, row)
  return sortTimeline([...byId.values()])
}

async function load() {
  loading.value = true
  failed.value = false
  try {
    const page = await coupleApi.timeline(null)
    rows.value = normalizeTimeline(page.items)
    nextCursor.value = page.nextCursor
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function loadMore() {
  if (loadingMore.value || !nextCursor.value) return
  loadingMore.value = true
  moreFailed.value = false
  try {
    const page = await coupleApi.timeline(nextCursor.value)
    rows.value = merge(rows.value, normalizeTimeline(page.items))
    nextCursor.value = page.nextCursor
  }
  catch {
    moreFailed.value = true
  }
  finally {
    loadingMore.value = false
  }
}

async function loadMedia() {
  try {
    media.value = (await memoriesApi.listMedia({}, null)).items.filter((item) => item.kind === 'Image')
  }
  catch {
    mediaFailed.value = true
  }
}

onMounted(() => {
  void load()
  void loadMedia()
})

function saved(entry: TimelineEntry) {
  rows.value = merge(rows.value, [{ kind: 'entry', id: entry.id, date: entry.date, entry }])
  adding.value = false
  editing.value = null
}

const removing = ref<TimelineEntry | null>(null)
const removeOpen = ref(false)
const removeBusy = ref(false)

function askRemove(entry: TimelineEntry) {
  removing.value = entry
  removeOpen.value = true
}

async function confirmRemove() {
  const entry = removing.value
  if (!entry || removeBusy.value) return
  removeBusy.value = true
  actionError.value = ''
  try {
    await coupleApi.removeEntry(entry.id)
    rows.value = rows.value.filter((row) => row.id !== entry.id)
    removeOpen.value = false
  }
  catch (caught) {
    removeOpen.value = false
    actionError.value = t(coupleErrorKey(toApiError(caught)))
  }
  finally {
    removeBusy.value = false
  }
}

const groups = computed(() => groupByYear(rows.value))
const day = (key: string) => formatDateKey(key, locale.value)
</script>

<template>
  <div class="timeline">
    <div v-if="!archived && !formOpen" class="cactions">
      <BaseButton data-testid="add-entry" @click="adding = true">{{ t('couple.timeline.add') }}</BaseButton>
    </div>

    <CoupleEntryForm v-if="formOpen" :key="editing?.id ?? 'new'" :space-id="spaceId" :entry="editing" :media="media" :media-failed="mediaFailed" @saved="saved" @cancel="adding = false; editing = null" />

    <p v-if="actionError" class="cfield__error" role="alert" data-testid="timeline-action-error">{{ actionError }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('couple.loadFailed')" @retry="load" /></BaseCard>
    <BaseCard v-else-if="!rows.length" data-testid="timeline-empty">
      <EmptyState :title="t('couple.timeline.emptyTitle')" :hint="t('couple.timeline.emptyHint')" />
    </BaseCard>
    <template v-else>
      <section v-for="group in groups" :key="group.year" :aria-labelledby="`year-${group.year}`" class="year">
        <h3 :id="`year-${group.year}`" class="year__title">{{ group.year }}</h3>
        <ol class="rail">
          <li v-for="row in group.rows" :key="row.id" class="item" :class="{ 'item--milestone': row.kind === 'milestone' }" :data-testid="row.kind === 'milestone' ? 'timeline-milestone' : 'timeline-entry'">
            <span class="item__dot" aria-hidden="true" />
            <template v-if="row.kind === 'milestone'">
              <p class="item__date">{{ day(row.date) }}</p>
              <p class="item__title">{{ row.label }}</p>
              <p class="cmuted">{{ t('couple.timeline.milestoneNote') }}</p>
            </template>
            <template v-else>
              <p class="item__date">{{ day(row.entry.date) }} · {{ t(`couple.timeline.kinds.${row.entry.kind}`) }}</p>
              <p class="item__title" data-testid="entry-title-text">{{ row.entry.title }}</p>
              <p v-if="row.entry.body" class="item__body">{{ row.entry.body }}</p>
              <ul v-if="row.entry.mediaItemIds.length" class="photos" :aria-label="t('couple.timeline.photos.attached', row.entry.mediaItemIds.length)">
                <template v-for="mediaId in row.entry.mediaItemIds" :key="mediaId">
                  <li v-if="thumbs.get(mediaId)"><img :src="thumbs.get(mediaId)" alt="" loading="lazy"></li>
                </template>
                <li v-if="row.entry.mediaItemIds.some((mediaId) => !thumbs.get(mediaId))" class="cmuted">{{ t('couple.timeline.photos.attached', row.entry.mediaItemIds.length) }}</li>
              </ul>
              <p class="cmuted">{{ t('couple.timeline.addedBy', { name: row.entry.createdBy.displayName }) }}</p>
              <div v-if="!archived && row.entry.canManage" class="cactions">
                <BaseButton variant="secondary" data-testid="edit-entry" :aria-label="t('couple.timeline.editNamed', { title: row.entry.title })" @click="editing = row.entry; adding = false">{{ t('common.edit') }}</BaseButton>
                <BaseButton variant="ghost" data-testid="delete-entry" :aria-label="t('couple.timeline.deleteNamed', { title: row.entry.title })" @click="askRemove(row.entry)">{{ t('common.delete') }}</BaseButton>
              </div>
            </template>
          </li>
        </ol>
      </section>
      <div v-if="nextCursor" class="more">
        <BaseButton variant="secondary" :loading="loadingMore" data-testid="load-more" @click="loadMore">{{ t('couple.loadMore') }}</BaseButton>
        <p v-if="moreFailed" class="cfield__error" role="alert">{{ t('couple.loadMoreFailed') }}</p>
      </div>
    </template>

    <BaseDialog v-model="removeOpen" :title="t('couple.timeline.deleteTitle')">
      <p>{{ t('couple.timeline.deleteBody', { title: removing?.title ?? '' }) }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="removeOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="removeBusy" data-testid="confirm-delete-entry" @click="confirmRemove">{{ t('common.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.timeline { display: grid; gap: var(--space-4); }
.year { display: grid; gap: var(--space-3); }
.year__title { margin: 0; color: var(--text-muted); font-size: 1rem; }
.rail { list-style: none; margin: 0; padding: 0 0 0 var(--space-5); border-left: 2px solid var(--border); display: grid; gap: var(--space-4); }
.item { position: relative; display: grid; gap: var(--space-1); min-width: 0; }
.item__dot { position: absolute; left: calc(-1 * var(--space-5) - 7px); top: 6px; width: 12px; height: 12px; border-radius: 50%; background: var(--accent); border: 2px solid var(--surface); }
.item--milestone .item__dot { background: var(--surface); border-color: var(--accent); }
.item p { margin: 0; }
.item__date { color: var(--text-muted); font-size: 0.85rem; }
.item__title { font-weight: 700; overflow-wrap: anywhere; }
.item__body { white-space: pre-wrap; overflow-wrap: anywhere; }
.photos { list-style: none; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; }
.photos img { width: 64px; height: 64px; object-fit: cover; border-radius: var(--radius-md); display: block; }
.more { display: grid; justify-items: center; gap: var(--space-2); }
</style>
