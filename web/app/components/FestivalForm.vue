<script setup lang="ts">
import type { Festival, FestivalFormErrors, FestivalFormField, FestivalFormState } from '~/utils/festivals'
import { buildFestivalBody, emptyFestivalForm, festivalToForm, maxFestivalDays, validateFestivalForm } from '~/utils/festivals'
import { hasTripErrors } from '~/utils/trips'

const props = defineProps<{
  idPrefix: string
  festival?: Festival | null
  save: (body: ReturnType<typeof buildFestivalBody>) => Promise<FestivalFormErrors | null>
}>()
const emit = defineEmits<{ cancel: [] }>()

const { t } = useI18n()
const form = reactive<FestivalFormState>(props.festival ? festivalToForm(props.festival) : emptyFestivalForm())
const errors = ref<FestivalFormErrors>({})
const serverErrors = ref<FestivalFormErrors>({})
const busy = ref(false)

const id = (field: string) => `${props.idPrefix}-${field}`
const message = (slot: FestivalFormField) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')
const order: FestivalFormField[] = ['name', 'location', 'startDate', 'endDate', 'url', 'notes']

onMounted(() => {
  document.getElementById(id('name'))?.focus()
})

async function submit() {
  if (busy.value) return
  serverErrors.value = {}
  errors.value = validateFestivalForm(form)
  const first = order.find((field) => errors.value[field])
  if (first) {
    document.getElementById(id(first))?.focus()
    return
  }
  busy.value = true
  try {
    const result = await props.save(buildFestivalBody(form))
    if (result && hasTripErrors(result)) serverErrors.value = result
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="tp-stack panel" novalidate :data-testid="festival ? 'edit-festival-form' : 'add-festival-form'" @submit.prevent="submit" @keydown.esc="emit('cancel')">
    <div class="tp-field">
      <label :for="id('name')" class="tp-label">{{ t('festivals.form.name') }}</label>
      <input :id="id('name')" v-model="form.name" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('name')" :aria-describedby="message('name') ? id('name-error') : undefined" data-testid="festival-name">
      <p v-if="message('name')" :id="id('name-error')" class="tp-error" role="alert" data-testid="error-name">{{ message('name') }}</p>
    </div>
    <div class="tp-field">
      <label :for="id('location')" class="tp-label">{{ t('festivals.form.location') }}</label>
      <input :id="id('location')" v-model="form.location" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('location')">
      <p v-if="message('location')" class="tp-error" role="alert">{{ message('location') }}</p>
    </div>
    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('startDate')" class="tp-label">{{ t('festivals.form.startDate') }}</label>
        <input :id="id('startDate')" v-model="form.startDate" class="tp-input" type="date" :aria-invalid="!!message('startDate')" data-testid="festival-start">
        <p v-if="message('startDate')" class="tp-error" role="alert" data-testid="error-start">{{ message('startDate') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('endDate')" class="tp-label">{{ t('festivals.form.endDate') }}</label>
        <input :id="id('endDate')" v-model="form.endDate" class="tp-input" type="date" :min="form.startDate || undefined" :aria-invalid="!!message('endDate')" data-testid="festival-end">
        <p v-if="message('endDate')" class="tp-error" role="alert" data-testid="error-end">{{ message('endDate') }}</p>
      </div>
    </div>
    <p class="tp-hint">{{ t('festivals.form.datesHint', { max: maxFestivalDays }) }}</p>
    <div class="tp-field">
      <label :for="id('url')" class="tp-label">{{ t('festivals.form.url') }}</label>
      <input :id="id('url')" v-model="form.url" class="tp-input" type="url" inputmode="url" autocomplete="off" :aria-invalid="!!message('url')">
      <p v-if="message('url')" class="tp-error" role="alert">{{ message('url') }}</p>
    </div>
    <div class="tp-field">
      <label :for="id('notes')" class="tp-label">{{ t('festivals.form.notes') }}</label>
      <textarea :id="id('notes')" v-model="form.notes" class="tp-input tp-input--area" rows="2" maxlength="1000" :aria-invalid="!!message('notes')" />
      <p v-if="message('notes')" class="tp-error" role="alert">{{ message('notes') }}</p>
    </div>
    <div class="tp-row">
      <BaseButton type="submit" :loading="busy" data-testid="save-festival">{{ festival ? t('common.save') : t('festivals.add') }}</BaseButton>
      <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.panel { padding: var(--space-3); background: var(--surface-2); border: 1px solid var(--border); border-radius: var(--radius-md); }
</style>
