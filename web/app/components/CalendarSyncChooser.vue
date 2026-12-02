<script setup lang="ts">
import type { AccountCalendar, CalendarConnection } from '~/utils/calendarSync'

const props = defineProps<{ connection: CalendarConnection, setup?: boolean }>()
const emit = defineEmits<{ saved: [connection: CalendarConnection, moved: boolean], close: [] }>()

const { t } = useI18n()
const syncApi = useCalendarSyncApi()

const calendars = ref<AccountCalendar[]>([])
const loading = ref(true)
const failed = ref(false)
const saving = ref(false)
const error = ref('')
const target = ref(targetChoice(props.connection))
const imports = ref<string[]>([...(props.connection.importCalendarIds ?? [])])

const sorted = computed(() => sortCalendars(calendars.value))
const writable = computed(() => sorted.value.filter((calendar) => calendar.writable))
const writesAllowed = computed(() => canWriteTo(props.connection.provider))
const usesExisting = computed(() => target.value !== dedicatedChoice)
const name = `chooser-${props.connection.id}`

async function load() {
  loading.value = true
  failed.value = false
  try {
    calendars.value = await syncApi.calendars(props.connection.id)
    const known = new Set(calendars.value.map((calendar) => calendar.id))
    imports.value = imports.value.filter((id) => known.has(id))
    if (usesExisting.value && !calendars.value.some((calendar) => calendar.id === target.value && calendar.writable)) target.value = dedicatedChoice
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function save() {
  if (saving.value) return
  saving.value = true
  error.value = ''
  const base = pickSettings(props.connection)
  const next = chooserSettings(base, writesAllowed.value ? target.value : dedicatedChoice, imports.value)
  const moved = writesAllowed.value && next.targetCalendarId !== base.targetCalendarId
  try {
    const updated = await syncApi.update(props.connection.id, next)
    emit('saved', connectionWithDefaults({ ...props.connection, ...next, ...updated }), moved)
  }
  catch (caught) {
    error.value = toApiError(caught).status === 400 ? t('calendar.sync.chooser.invalid') : t('calendar.sync.actionFailed')
  }
  finally {
    saving.value = false
  }
}

onMounted(load)
</script>

<template>
  <form class="chooser" :aria-busy="loading || saving" data-testid="sync-chooser" @submit.prevent="save">
    <h4 class="chooser__title">{{ setup ? t('calendar.sync.chooser.setupTitle') : t('calendar.sync.chooser.title') }}</h4>
    <LoadingState v-if="loading" />
    <ErrorState v-else-if="failed" :message="t('calendar.sync.chooser.loadFailed')" @retry="load" />
    <template v-else>
      <fieldset v-if="writesAllowed" class="group" data-testid="chooser-target">
        <legend class="group__legend">{{ t('calendar.sync.chooser.targetLegend') }}</legend>
        <label class="option">
          <input v-model="target" type="radio" :name="name" :value="dedicatedChoice" class="option__input" data-testid="target-dedicated">
          <span class="option__text">
            <span class="option__label">{{ t('calendar.sync.chooser.dedicated') }} <span class="tag">{{ t('calendar.sync.chooser.recommended') }}</span></span>
            <span class="muted small">{{ t('calendar.sync.chooser.dedicatedHint') }}</span>
          </span>
        </label>
        <label v-for="calendar in writable" :key="calendar.id" class="option">
          <input v-model="target" type="radio" :name="name" :value="calendar.id" class="option__input" :data-testid="`target-${calendar.id}`">
          <span class="option__text">
            <span class="option__label">
              <span v-if="calendar.color" class="dot" :style="{ background: calendar.color }" aria-hidden="true" />
              {{ calendar.name }}
              <span v-if="calendar.primary" class="tag">{{ t('calendar.sync.chooser.primary') }}</span>
            </span>
          </span>
        </label>
        <p v-if="!writable.length" class="muted small" data-testid="chooser-no-writable">{{ t('calendar.sync.chooser.noWritable') }}</p>
        <p v-if="usesExisting" class="warning" role="note" data-testid="chooser-warning">{{ t('calendar.sync.chooser.warning') }}</p>
      </fieldset>

      <fieldset class="group" data-testid="chooser-import">
        <legend class="group__legend">{{ t('calendar.sync.chooser.importLegend') }}</legend>
        <p class="muted small">{{ t('calendar.sync.chooser.importHint') }}</p>
        <p v-if="!sorted.length" class="muted small" data-testid="chooser-empty">{{ t('calendar.sync.chooser.empty') }}</p>
        <label v-for="calendar in sorted" :key="calendar.id" class="option">
          <input
            type="checkbox"
            class="option__input"
            :checked="imports.includes(calendar.id)"
            :data-testid="`import-${calendar.id}`"
            @change="imports = toggleId(imports, calendar.id, ($event.target as HTMLInputElement).checked)"
          >
          <span class="option__text">
            <span class="option__label">
              <span v-if="calendar.color" class="dot" :style="{ background: calendar.color }" aria-hidden="true" />
              {{ calendar.name }}
            </span>
          </span>
        </label>
      </fieldset>

      <p v-if="error" class="error" role="alert" data-testid="chooser-error">{{ error }}</p>
      <div class="actions">
        <BaseButton type="submit" :loading="saving" data-testid="chooser-save">{{ t('calendar.sync.chooser.save') }}</BaseButton>
        <BaseButton v-if="!setup" variant="secondary" type="button" data-testid="chooser-cancel" @click="emit('close')">{{ t('common.cancel') }}</BaseButton>
        <BaseButton v-else variant="secondary" type="button" data-testid="chooser-skip" @click="emit('close')">{{ t('calendar.sync.chooser.later') }}</BaseButton>
      </div>
    </template>
  </form>
</template>

<style scoped>
.chooser { display: grid; gap: var(--space-3); padding: var(--space-3); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface); }
.chooser__title { margin: 0; }
.group { display: grid; gap: var(--space-1); margin: 0; padding: 0; border: 0; min-width: 0; }
.group__legend { padding: 0; font-weight: 700; margin-bottom: var(--space-1); }
.option { display: flex; align-items: flex-start; gap: var(--space-3); min-height: 44px; padding: var(--space-2) 0; cursor: pointer; }
.option__input { width: 24px; height: 24px; accent-color: var(--accent); flex: none; margin-top: 2px; }
.option__text { display: grid; gap: 2px; min-width: 0; }
.option__label { font-weight: 600; overflow-wrap: anywhere; }
.dot { display: inline-block; width: 10px; height: 10px; border-radius: 50%; margin-right: var(--space-1); }
.tag { display: inline-block; margin-left: var(--space-1); padding: 0 6px; border: 1px solid var(--border); border-radius: 6px; font-size: 0.75rem; font-weight: 700; color: var(--text-muted); }
.muted { margin: 0; color: var(--text-muted); }
.small { font-size: 0.9rem; }
.warning { margin: var(--space-2) 0 0; padding: var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--warning, currentcolor); }
.error { margin: 0; color: var(--danger); }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); }
</style>
