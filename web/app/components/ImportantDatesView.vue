<script setup lang="ts">
import type { ImportantDate } from '~/utils/calendar'

const props = defineProps<{ spaceId: string, spaceType?: string }>()

const { t, localeProperties } = useI18n()
const datesApi = useImportantDatesApi(props.spaceId)
const locale = computed(() => localeProperties.value.language ?? 'en')
const couple = computed(() => props.spaceType === 'Couple')
const today = todayKey()

const items = ref<ImportantDate[]>([])
const loading = ref(true)
const failed = ref(false)
const statusMessage = ref('')

async function load() {
  loading.value = true
  failed.value = false
  try {
    items.value = await datesApi.list()
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

const formOpen = ref(false)
const editing = ref<ImportantDate | null>(null)

function openCreate() {
  editing.value = null
  formOpen.value = true
}

function openEdit(item: ImportantDate) {
  editing.value = item
  formOpen.value = true
}

function onSaved() {
  statusMessage.value = t(editing.value ? 'calendar.dates.updated' : 'calendar.dates.created')
  void load()
}

const removing = ref<ImportantDate | null>(null)
const removeOpen = computed({
  get: () => removing.value !== null,
  set: (value: boolean) => {
    if (!value) removing.value = null
  },
})
const removeBusy = ref(false)
const removeError = ref('')

function askRemove(item: ImportantDate) {
  removeError.value = ''
  removing.value = item
}

async function confirmRemove() {
  const item = removing.value
  if (!item || removeBusy.value) return
  removeBusy.value = true
  removeError.value = ''
  try {
    await datesApi.remove(item.id)
    items.value = items.value.filter((entry) => entry.id !== item.id)
    removing.value = null
    statusMessage.value = t('calendar.dates.deleted')
  }
  catch (caught) {
    if (toApiError(caught).status === 404) {
      items.value = items.value.filter((entry) => entry.id !== item.id)
      removing.value = null
    }
    else removeError.value = t(`calendar.dates.errors.${dateErrorKey(toApiError(caught).status)}`)
  }
  finally {
    removeBusy.value = false
  }
}

function kindLabel(kind: ImportantDate['kind']): string {
  return t(couple.value ? `calendar.dates.coupleKinds.${kind}` : `calendar.kinds.${kind}`)
}

function nextText(item: ImportantDate): string {
  if (!item.repeatsYearly) return formatDateKey(item.date, locale.value)
  const next = nextOccurrence(item.date, today)
  const days = daysBetween(today, next)
  const when = formatDateKey(next, locale.value)
  if (days === 0) return t('calendar.dates.nextToday', { date: when })
  return t('calendar.dates.next', { date: when, n: days }, days)
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="dates">
    <div class="head">
      <h2>{{ t('calendar.dates.title') }}</h2>
      <BaseButton data-testid="add-date" @click="openCreate">{{ t('calendar.dates.add') }}</BaseButton>
    </div>
    <p class="muted">{{ couple ? t('calendar.dates.introCouple') : t('calendar.dates.intro') }}</p>
    <p class="visually-hidden" role="status" aria-live="polite" data-testid="date-status">{{ statusMessage }}</p>

    <LoadingState v-if="loading && !items.length" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('calendar.dates.loadFailed')" @retry="load" /></BaseCard>
    <BaseCard v-else-if="!items.length" data-testid="dates-empty">
      <EmptyState :title="couple ? t('calendar.dates.emptyTitleCouple') : t('calendar.dates.emptyTitle')" :hint="couple ? t('calendar.dates.emptyHintCouple') : t('calendar.dates.emptyHint')">
        <BaseButton variant="secondary" @click="openCreate">{{ t('calendar.dates.add') }}</BaseButton>
      </EmptyState>
    </BaseCard>
    <ul v-else class="cards" data-testid="date-list">
      <li v-for="item in items" :key="item.id">
        <BaseCard class="item" data-testid="date-card">
          <div class="item__top">
            <svg class="item__icon" viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="calendarIconPaths.important_date" /></svg>
            <div class="item__main">
              <h3 class="item__title" data-testid="date-title">{{ item.title }}</h3>
              <p class="item__meta"><StatusBadge>{{ kindLabel(item.kind) }}</StatusBadge> <StatusBadge v-if="item.repeatsYearly">{{ t('calendar.dates.yearly') }}</StatusBadge></p>
              <p class="item__meta" data-testid="date-next">{{ nextText(item) }}</p>
              <p class="item__meta">{{ t('calendar.dates.originalDate', { date: formatDateKey(item.date, locale) }) }} · {{ t(`calendar.dates.remind.${item.remindDaysBefore}`) }}</p>
              <p v-if="item.notes" class="item__notes">{{ item.notes }}</p>
              <p class="item__meta">{{ t('calendar.dates.addedBy', { name: item.createdBy.userId && item.createdBy.displayName ? item.createdBy.displayName : t('people.formerMember') }) }}</p>
            </div>
          </div>
          <div v-if="item.canManage" class="item__actions">
            <BaseButton variant="secondary" data-testid="edit-date" :aria-label="t('calendar.dates.editLabel', { title: item.title })" @click="openEdit(item)">{{ t('calendar.dates.edit') }}</BaseButton>
            <BaseButton variant="secondary" data-testid="delete-date" :aria-label="t('calendar.dates.deleteLabel', { title: item.title })" @click="askRemove(item)">{{ t('calendar.dates.delete') }}</BaseButton>
          </div>
        </BaseCard>
      </li>
    </ul>

    <ImportantDateFormDialog v-model="formOpen" :space-id="spaceId" :space-type="spaceType" :date="editing" @saved="onSaved" />

    <BaseDialog v-model="removeOpen" :title="t('calendar.dates.deleteTitle')">
      <p>{{ t('calendar.dates.deleteHint') }}</p>
      <p v-if="removing" class="excerpt">{{ removing.title }}</p>
      <p v-if="removeError" class="error" role="alert" data-testid="delete-failed">{{ removeError }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="cancel-delete" @click="removing = null">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="removeBusy" data-testid="confirm-delete" @click="confirmRemove">{{ t('calendar.dates.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.dates { display: grid; gap: var(--space-4); }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
.muted { margin: 0; color: var(--text-muted); }
.error { margin: 0; color: var(--danger); }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.item { display: grid; gap: var(--space-3); }
.item__top { display: flex; gap: var(--space-3); align-items: flex-start; }
.item__icon { flex: none; margin-top: 4px; color: var(--accent); }
.item__main { display: grid; gap: var(--space-1); min-width: 0; }
.item__title { margin: 0; font-size: 1.1rem; overflow-wrap: anywhere; }
.item__meta { margin: 0; color: var(--text-muted); font-size: 0.9rem; display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; }
.item__notes { margin: 0; overflow-wrap: anywhere; }
.item__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.excerpt { margin: 0; padding: var(--space-3); background: var(--surface-2); border-radius: var(--radius-md); overflow-wrap: anywhere; max-width: 400px; }
</style>
