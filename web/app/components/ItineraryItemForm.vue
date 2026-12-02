<script setup lang="ts">
import type { ItineraryFormErrors, ItineraryFormField, ItineraryFormState, ItineraryItem } from '~/utils/trips'
import {
  buildItineraryBody, emptyItineraryForm, hasTripErrors, itineraryIconPaths, itineraryKinds, itineraryToForm, validateItineraryForm,
} from '~/utils/trips'

const props = defineProps<{
  idPrefix: string
  day: string
  item?: ItineraryItem | null
  range: { startDate: string | null, endDate: string | null }
  save: (body: ReturnType<typeof buildItineraryBody>) => Promise<ItineraryFormErrors | null>
}>()
const emit = defineEmits<{ cancel: [] }>()

const { t } = useI18n()
const form = reactive<ItineraryFormState>(props.item ? itineraryToForm(props.item) : emptyItineraryForm(props.day))
const errors = ref<ItineraryFormErrors>({})
const serverErrors = ref<ItineraryFormErrors>({})
const busy = ref(false)
const hasRange = computed(() => !!props.range.startDate && !!props.range.endDate)

const id = (field: string) => `${props.idPrefix}-${field}`
const message = (slot: ItineraryFormField) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')
const order: ItineraryFormField[] = ['title', 'day', 'startTime', 'endTime', 'location', 'url', 'notes']

onMounted(() => {
  document.getElementById(id('title'))?.focus()
})

async function submit() {
  if (busy.value) return
  serverErrors.value = {}
  errors.value = validateItineraryForm(form, hasRange.value ? props.range : null)
  const first = order.find((field) => errors.value[field])
  if (first) {
    document.getElementById(id(first))?.focus()
    return
  }
  busy.value = true
  try {
    const result = await props.save(buildItineraryBody(form))
    if (result && hasTripErrors(result)) serverErrors.value = result
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="tp-stack panel" novalidate :data-testid="item ? 'edit-itinerary-form' : 'add-itinerary-form'" @submit.prevent="submit" @keydown.esc="emit('cancel')">
    <div class="tp-field">
      <label :for="id('title')" class="tp-label">{{ t('trips.itinerary.form.title') }}</label>
      <input :id="id('title')" v-model="form.title" class="tp-input" type="text" maxlength="100" autocomplete="off" enterkeyhint="done" :aria-invalid="!!message('title')" :aria-describedby="message('title') ? id('title-error') : undefined" data-testid="itinerary-title">
      <p v-if="message('title')" :id="id('title-error')" class="tp-error" role="alert" data-testid="error-title">{{ message('title') }}</p>
    </div>

    <fieldset class="kinds">
      <legend class="tp-label">{{ t('trips.itinerary.form.kind') }}</legend>
      <div class="tp-chips">
        <button v-for="kind in itineraryKinds" :key="kind" type="button" class="tp-chip kind" :aria-pressed="form.kind === kind" :data-testid="`kind-${kind}`" @click="form.kind = kind">
          <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="itineraryIconPaths[kind]" /></svg>
          {{ t(`trips.itinerary.kinds.${kind}`) }}
        </button>
      </div>
    </fieldset>

    <div class="tp-field">
      <label :for="id('day')" class="tp-label">{{ t('trips.itinerary.form.day') }}</label>
      <input :id="id('day')" v-model="form.day" class="tp-input" type="date" :min="range.startDate ?? undefined" :max="range.endDate ?? undefined" :aria-invalid="!!message('day')" data-testid="itinerary-day">
      <p v-if="message('day')" class="tp-error" role="alert" data-testid="error-day">{{ message('day') }}</p>
    </div>

    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('startTime')" class="tp-label">{{ t('trips.itinerary.form.startTime') }}</label>
        <input :id="id('startTime')" v-model="form.startTime" class="tp-input" type="time" :aria-invalid="!!message('startTime')" data-testid="itinerary-start">
        <p v-if="message('startTime')" class="tp-error" role="alert">{{ message('startTime') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('endTime')" class="tp-label">{{ t('trips.itinerary.form.endTime') }}</label>
        <input :id="id('endTime')" v-model="form.endTime" class="tp-input" type="time" :aria-invalid="!!message('endTime')" data-testid="itinerary-end">
        <p v-if="message('endTime')" class="tp-error" role="alert" data-testid="error-end">{{ message('endTime') }}</p>
      </div>
    </div>

    <div class="tp-field">
      <label :for="id('location')" class="tp-label">{{ t('trips.itinerary.form.location') }}</label>
      <input :id="id('location')" v-model="form.location" class="tp-input" type="text" maxlength="150" autocomplete="off" :aria-invalid="!!message('location')">
      <p v-if="message('location')" class="tp-error" role="alert">{{ message('location') }}</p>
    </div>
    <div class="tp-field">
      <label :for="id('url')" class="tp-label">{{ t('trips.itinerary.form.url') }}</label>
      <input :id="id('url')" v-model="form.url" class="tp-input" type="url" inputmode="url" autocomplete="off" :aria-invalid="!!message('url')">
      <p v-if="message('url')" class="tp-error" role="alert">{{ message('url') }}</p>
    </div>
    <div class="tp-field">
      <label :for="id('notes')" class="tp-label">{{ t('trips.itinerary.form.notes') }}</label>
      <textarea :id="id('notes')" v-model="form.notes" class="tp-input tp-input--area" rows="2" maxlength="1000" :aria-invalid="!!message('notes')" />
      <p v-if="message('notes')" class="tp-error" role="alert">{{ message('notes') }}</p>
    </div>

    <div class="tp-row">
      <BaseButton type="submit" :loading="busy" data-testid="save-itinerary">{{ item ? t('common.save') : t('trips.itinerary.add') }}</BaseButton>
      <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.panel { padding: var(--space-3); background: var(--surface-2); border: 1px solid var(--border); border-radius: var(--radius-md); }
.kinds { border: 0; margin: 0; padding: 0; min-width: 0; display: grid; gap: var(--space-2); }
.kind { display: inline-flex; align-items: center; gap: var(--space-2); }
</style>
