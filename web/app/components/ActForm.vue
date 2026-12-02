<script setup lang="ts">
import type { ActFormErrors, ActFormField, ActFormState, FestivalAct } from '~/utils/festivals'
import { actToForm, buildActBody, emptyActForm, validateActForm } from '~/utils/festivals'
import { hasTripErrors } from '~/utils/trips'

const props = defineProps<{
  idPrefix: string
  day: string
  stages: readonly string[]
  act?: FestivalAct | null
  save: (body: ReturnType<typeof buildActBody>) => Promise<ActFormErrors | null>
}>()
const emit = defineEmits<{ cancel: [] }>()

const { t } = useI18n()
const form = reactive<ActFormState>(props.act ? actToForm(props.act) : emptyActForm(props.day))
const errors = ref<ActFormErrors>({})
const serverErrors = ref<ActFormErrors>({})
const busy = ref(false)

const id = (field: string) => `${props.idPrefix}-${field}`
const message = (slot: ActFormField) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')
const order: ActFormField[] = ['name', 'stage', 'startsAt', 'endsAt', 'notes']

onMounted(() => {
  document.getElementById(id('name'))?.focus()
})

async function submit() {
  if (busy.value) return
  serverErrors.value = {}
  errors.value = validateActForm(form)
  const first = order.find((field) => errors.value[field])
  if (first) {
    document.getElementById(id(first))?.focus()
    return
  }
  busy.value = true
  try {
    const result = await props.save(buildActBody(form))
    if (result && hasTripErrors(result)) serverErrors.value = result
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="tp-stack panel" novalidate :data-testid="act ? 'edit-act-form' : 'add-act-form'" @submit.prevent="submit" @keydown.esc="emit('cancel')">
    <div class="tp-field">
      <label :for="id('name')" class="tp-label">{{ t('festivals.acts.form.name') }}</label>
      <input :id="id('name')" v-model="form.name" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('name')" :aria-describedby="message('name') ? id('name-error') : undefined" data-testid="act-name">
      <p v-if="message('name')" :id="id('name-error')" class="tp-error" role="alert" data-testid="error-name">{{ message('name') }}</p>
    </div>
    <div class="tp-field">
      <label :for="id('stage')" class="tp-label">{{ t('festivals.acts.form.stage') }}</label>
      <input :id="id('stage')" v-model="form.stage" class="tp-input" type="text" maxlength="60" autocomplete="off" :list="id('stages')" :aria-invalid="!!message('stage')" data-testid="act-stage">
      <datalist :id="id('stages')"><option v-for="stage in stages" :key="stage" :value="stage" /></datalist>
      <p v-if="message('stage')" class="tp-error" role="alert">{{ message('stage') }}</p>
    </div>
    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('startsAt')" class="tp-label">{{ t('festivals.acts.form.startsAt') }}</label>
        <input :id="id('startsAt')" v-model="form.startsAt" class="tp-input" type="datetime-local" :aria-invalid="!!message('startsAt')" data-testid="act-start">
        <p v-if="message('startsAt')" class="tp-error" role="alert" data-testid="error-start">{{ message('startsAt') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('endsAt')" class="tp-label">{{ t('festivals.acts.form.endsAt') }}</label>
        <input :id="id('endsAt')" v-model="form.endsAt" class="tp-input" type="datetime-local" :aria-invalid="!!message('endsAt')" data-testid="act-end">
        <p v-if="message('endsAt')" class="tp-error" role="alert" data-testid="error-end">{{ message('endsAt') }}</p>
      </div>
    </div>
    <div class="tp-field">
      <label :for="id('notes')" class="tp-label">{{ t('festivals.acts.form.notes') }}</label>
      <textarea :id="id('notes')" v-model="form.notes" class="tp-input tp-input--area" rows="2" maxlength="1000" :aria-invalid="!!message('notes')" />
      <p v-if="message('notes')" class="tp-error" role="alert">{{ message('notes') }}</p>
    </div>
    <div class="tp-row">
      <BaseButton type="submit" :loading="busy" data-testid="save-act">{{ act ? t('common.save') : t('festivals.acts.add') }}</BaseButton>
      <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.panel { padding: var(--space-3); background: var(--surface-2); border: 1px solid var(--border); border-radius: var(--radius-md); }
</style>
