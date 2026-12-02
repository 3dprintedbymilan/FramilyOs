<script setup lang="ts">
import type { DateFormField, DateFormState, ImportantDate } from '~/utils/calendar'

const props = defineProps<{ spaceId: string, spaceType?: string, date?: ImportantDate | null }>()
const emit = defineEmits<{ saved: [date: ImportantDate] }>()
const open = defineModel<boolean>({ default: false })

const { t } = useI18n()
const datesApi = useImportantDatesApi(props.spaceId)

const form = reactive<DateFormState>(defaultDateForm(props.spaceType))
const errors = ref<Partial<Record<DateFormField, string>>>({})
const serverErrors = ref<Partial<Record<DateFormField, string>>>({})
const failure = ref('')
const busy = ref(false)

const editing = computed(() => !!props.date)
const couple = computed(() => props.spaceType === 'Couple')
const kindPrefix = computed(() => (couple.value ? 'calendar.dates.coupleKinds' : 'calendar.kinds'))

function message(field: DateFormField): string {
  const issue = errors.value[field]
  return issue ? t(`calendar.dates.errors.${field}.${issue}`) : serverErrors.value[field] ?? ''
}

watch(open, (value) => {
  if (!value) return
  Object.assign(form, props.date ? dateToForm(props.date) : defaultDateForm(props.spaceType))
  errors.value = {}
  serverErrors.value = {}
  failure.value = ''
})

const ids: Record<DateFormField, string> = {
  title: 'date-title',
  date: 'date-date',
  kind: 'date-kind',
  remindDaysBefore: 'date-remind',
  notes: 'date-notes',
}

function focusFirstError() {
  void nextTick(() => {
    const first = (Object.keys(ids) as DateFormField[]).find((field) => errors.value[field])
    if (first) document.getElementById(ids[first])?.focus()
  })
}

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  errors.value = validateDateForm(form)
  if (Object.keys(errors.value).length) {
    focusFirstError()
    return
  }
  busy.value = true
  try {
    const body = buildDateBody(form)
    const saved = props.date ? await datesApi.update(props.date.id, body) : await datesApi.create(body)
    open.value = false
    emit('saved', saved)
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = mapDateServerFields(error.fields)
    if (!Object.keys(serverErrors.value).length) failure.value = t(`calendar.dates.errors.${dateErrorKey(error.status)}`)
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <BaseDialog v-model="open" :title="editing ? t('calendar.dates.form.editTitle') : t('calendar.dates.form.createTitle')">
    <form id="date-form" class="form" novalidate data-testid="date-form" @submit.prevent="submit">
      <div class="field">
        <label for="date-title" class="field__label">{{ t('calendar.dates.form.title') }}</label>
        <input id="date-title" v-model="form.title" class="field__input" type="text" maxlength="80" autocomplete="off" :placeholder="couple ? t('calendar.dates.form.titlePlaceholderCouple') : t('calendar.dates.form.titlePlaceholder')" :aria-invalid="!!message('title')" :aria-describedby="message('title') ? 'date-title-error' : undefined">
        <p v-if="message('title')" id="date-title-error" class="field__error" role="alert" data-testid="error-title">{{ message('title') }}</p>
      </div>

      <div class="field">
        <label for="date-date" class="field__label">{{ t('calendar.dates.form.date') }}</label>
        <input id="date-date" v-model="form.date" class="field__input" type="date" :aria-invalid="!!message('date')" :aria-describedby="message('date') ? 'date-date-error' : 'date-date-hint'">
        <p id="date-date-hint" class="field__hint">{{ t('calendar.dates.form.dateHint') }}</p>
        <p v-if="message('date')" id="date-date-error" class="field__error" role="alert" data-testid="error-date">{{ message('date') }}</p>
      </div>

      <div class="field">
        <label for="date-kind" class="field__label">{{ t('calendar.dates.form.kind') }}</label>
        <select id="date-kind" v-model="form.kind" class="field__input">
          <option v-for="kind in dateKinds" :key="kind" :value="kind">{{ t(`${kindPrefix}.${kind}`) }}</option>
        </select>
        <p v-if="message('kind')" class="field__error" role="alert">{{ message('kind') }}</p>
      </div>

      <label class="check" for="date-repeats">
        <input id="date-repeats" v-model="form.repeatsYearly" type="checkbox" class="check__input" data-testid="date-repeats">
        <span>{{ t('calendar.dates.form.repeats') }}</span>
      </label>

      <div class="field">
        <label for="date-remind" class="field__label">{{ t('calendar.dates.form.remind') }}</label>
        <select id="date-remind" v-model.number="form.remindDaysBefore" class="field__input">
          <option v-for="days in remindOptions" :key="days" :value="days">{{ t(`calendar.dates.remind.${days}`) }}</option>
        </select>
        <p v-if="message('remindDaysBefore')" class="field__error" role="alert">{{ message('remindDaysBefore') }}</p>
      </div>

      <div class="field">
        <label for="date-notes" class="field__label">{{ t('calendar.dates.form.notes') }}</label>
        <textarea id="date-notes" v-model="form.notes" class="field__input field__input--area" rows="3" maxlength="300" :aria-invalid="!!message('notes')" :aria-describedby="message('notes') ? 'date-notes-error' : undefined" />
        <p v-if="message('notes')" id="date-notes-error" class="field__error" role="alert">{{ message('notes') }}</p>
      </div>

      <p v-if="failure" class="field__error" role="alert" data-testid="form-error">{{ failure }}</p>
    </form>
    <template #actions>
      <BaseButton variant="secondary" data-testid="cancel-date" @click="open = false">{{ t('common.cancel') }}</BaseButton>
      <BaseButton type="submit" form="date-form" :loading="busy" data-testid="submit-date">{{ busy ? t('calendar.dates.form.saving') : t('calendar.dates.form.save') }}</BaseButton>
    </template>
  </BaseDialog>
</template>

<style scoped>
.form { display: grid; gap: var(--space-3); width: 400px; max-width: 100%; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; min-width: 0; width: 100%; }
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__hint { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.check { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; cursor: pointer; }
.check__input { width: 24px; height: 24px; flex: none; accent-color: var(--accent); }
</style>
