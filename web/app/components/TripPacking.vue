<script setup lang="ts">
import type { ListDetail } from '~/utils/lists'
import type { SpaceRole } from '~/utils/spaces'
import type { PackingList, PackingTemplate, Trip } from '~/utils/trips'
import { isParticipant, normalizePacking, packingTemplates, tripErrorKey } from '~/utils/trips'

const props = defineProps<{ spaceId: string, trip: Trip, myRole: SpaceRole }>()
const emit = defineEmits<{ changed: [] }>()

const { t } = useI18n()
const { meId } = useAuthorText()
const tripsApi = useTripsApi(props.spaceId)

const lists = ref<PackingList[]>([])
const selectedId = ref<string | null>(null)
const loading = ref(true)
const failed = ref(false)
const error = ref('')
const announcement = ref('')
const title = ref('')
const titleError = ref('')
const template = ref<PackingTemplate>('beach')
const busy = ref(false)

const canEdit = computed(() => isParticipant(props.trip, meId.value) && props.trip.status !== 'Cancelled')
const selected = computed(() => lists.value.find((list) => list.id === selectedId.value) ?? null)

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

async function load() {
  loading.value = true
  failed.value = false
  try {
    lists.value = normalizePacking(await tripsApi.packing(props.trip.id))
    if (!selected.value) selectedId.value = lists.value[0]?.id ?? null
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

onMounted(() => {
  void load()
})

function select(id: string) {
  selectedId.value = id
}

function onChanged(list: ListDetail) {
  lists.value = lists.value.map((entry) => (entry.id === list.id ? { ...entry, title: list.title, itemCount: list.itemCount, doneCount: list.doneCount } : entry))
  emit('changed')
}

async function onDeleted() {
  const gone = selectedId.value
  lists.value = lists.value.filter((entry) => entry.id !== gone)
  selectedId.value = lists.value[0]?.id ?? null
  say(t('trips.packing.announceDeleted'))
  emit('changed')
}

async function run(work: () => Promise<unknown>, fallback: string) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    const created = normalizePacking([await work()])[0]
    if (created) {
      lists.value = [...lists.value.filter((entry) => entry.id !== created.id), created]
      selectedId.value = created.id
      say(t('trips.packing.announceCreated', { title: created.title }))
    }
    // The template endpoint may fill the list server-side, so refresh the counts afterwards.
    void silentReload()
    emit('changed')
  }
  catch (caught) {
    error.value = t(tripErrorKey(toApiError(caught), fallback))
  }
  finally {
    busy.value = false
  }
}

async function silentReload() {
  try {
    lists.value = normalizePacking(await tripsApi.packing(props.trip.id))
  }
  catch { /* keep what is on screen */ }
}

function createList() {
  titleError.value = ''
  const value = title.value.trim()
  if (!value) {
    titleError.value = t('trips.packing.validation.titleRequired')
    document.getElementById('packing-title')?.focus()
    return
  }
  if (Array.from(value).length > 80) {
    titleError.value = t('trips.packing.validation.titleTooLong')
    return
  }
  void run(() => tripsApi.addPacking(props.trip.id, value), 'trips.errors.packingFailed').then(() => {
    if (!error.value) title.value = ''
  })
}

const fromTemplate = () => run(() => tripsApi.packingFromTemplate(props.trip.id, template.value), 'trips.errors.packingFailed')
</script>

<template>
  <div class="tp-stack">
    <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
    <p v-if="error" class="tp-error" role="alert" data-testid="packing-error">{{ error }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('trips.packing.loadFailed')" @retry="load" /></BaseCard>
    <template v-else>
      <p v-if="!canEdit" class="tp-hint" data-testid="packing-readonly">{{ t('trips.packing.readOnly') }}</p>

      <BaseCard v-if="canEdit" class="creators">
        <form class="tp-row add" novalidate data-testid="packing-form" @submit.prevent="createList">
          <div class="tp-field grow">
            <label for="packing-title" class="tp-label">{{ t('trips.packing.newLabel') }}</label>
            <input id="packing-title" v-model="title" class="tp-input" type="text" maxlength="80" autocomplete="off" enterkeyhint="done" :aria-invalid="!!titleError" data-testid="packing-title">
            <p v-if="titleError" class="tp-error" role="alert" data-testid="error-packing-title">{{ titleError }}</p>
          </div>
          <BaseButton type="submit" :loading="busy" data-testid="create-packing">{{ t('trips.packing.create') }}</BaseButton>
        </form>
        <form class="tp-row add" novalidate data-testid="template-form" @submit.prevent="fromTemplate">
          <div class="tp-field grow">
            <label for="packing-template" class="tp-label">{{ t('trips.packing.templateLabel') }}</label>
            <select id="packing-template" v-model="template" class="tp-input" data-testid="packing-template">
              <option v-for="name in packingTemplates" :key="name" :value="name">{{ t(`trips.packing.templates.${name}`) }}</option>
            </select>
          </div>
          <BaseButton type="submit" variant="secondary" :loading="busy" data-testid="create-from-template">{{ t('trips.packing.useTemplate') }}</BaseButton>
        </form>
        <p class="tp-hint">{{ t('trips.packing.templateHint') }}</p>
      </BaseCard>

      <BaseCard v-if="!lists.length" data-testid="packing-empty">
        <EmptyState :title="t('trips.packing.emptyTitle')" :hint="t('trips.packing.emptyHint')" />
      </BaseCard>

      <template v-else>
        <div class="tp-tabs" role="group" :aria-label="t('trips.packing.listsLabel')" data-testid="packing-lists">
          <button
            v-for="list in lists"
            :key="list.id"
            type="button"
            class="tp-tab"
            :aria-pressed="selectedId === list.id"
            :data-testid="`packing-list-${list.id}`"
            @click="select(list.id)"
          >
            {{ list.title }} ({{ list.doneCount }}/{{ list.itemCount }})
          </button>
        </div>
        <ListDetailView v-if="selected" :key="selected.id" :space-id="spaceId" :list-id="selected.id" :my-role="myRole" embedded @changed="onChanged" @deleted="onDeleted" />
      </template>
    </template>
  </div>
</template>

<style scoped>
.creators { display: grid; gap: var(--space-3); }
.add { align-items: flex-end; margin-bottom: var(--space-3); }
.grow { flex: 1 1 200px; }
</style>
