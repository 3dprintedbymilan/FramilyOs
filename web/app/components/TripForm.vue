<script setup lang="ts">
import type { Trip, TripFormErrors, TripFormField } from '~/utils/trips'
import {
  buildTripBody, defaultTripForm, hasTripErrors, manualTripStatuses, mapTripServerFields, supportedCurrencies, tripErrorKey, tripToForm, validateTripForm,
} from '~/utils/trips'

const props = defineProps<{ spaceId: string, trip?: Trip | null }>()
const emit = defineEmits<{ saved: [trip: Trip], cancel: [] }>()

const { t, localeProperties } = useI18n()
const locale = computed(() => localeProperties.value.language ?? 'en')
const tripsApi = useTripsApi(props.spaceId)

const editing = computed(() => !!props.trip)
const form = reactive(props.trip ? tripToForm(props.trip, locale.value) : defaultTripForm())
const errors = ref<TripFormErrors>({})
const serverErrors = ref<TripFormErrors>({})
const failure = ref('')
const busy = ref(false)
const canPickStatus = computed(() => !!props.trip && props.trip.status !== 'Cancelled')

const message = (slot: TripFormField) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')
const ids: Record<TripFormField, string> = {
  name: 'trip-name', destination: 'trip-destination', startDate: 'trip-start', endDate: 'trip-end', description: 'trip-description', budget: 'trip-budget', currency: 'trip-currency',
}

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  errors.value = validateTripForm(form, locale.value)
  const first = (Object.keys(errors.value) as TripFormField[])[0]
  if (first) {
    void nextTick(() => document.getElementById(ids[first])?.focus())
    return
  }
  busy.value = true
  try {
    const body = buildTripBody(form, locale.value, canPickStatus.value)
    emit('saved', props.trip ? await tripsApi.update(props.trip.id, body) : await tripsApi.create(body))
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = mapTripServerFields(error.fields)
    if (!hasTripErrors(serverErrors.value)) failure.value = t(tripErrorKey(error, 'trips.form.saveFailed'))
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="tp-stack form" novalidate data-testid="trip-form" @submit.prevent="submit">
    <div class="tp-field">
      <label :for="ids.name" class="tp-label">{{ t('trips.form.name') }}</label>
      <input :id="ids.name" v-model="form.name" class="tp-input" type="text" maxlength="80" autocomplete="off" :aria-invalid="!!message('name')" :aria-describedby="message('name') ? 'trip-name-error' : undefined" data-testid="trip-name">
      <p v-if="message('name')" id="trip-name-error" class="tp-error" role="alert" data-testid="error-name">{{ message('name') }}</p>
    </div>

    <div class="tp-field">
      <label :for="ids.destination" class="tp-label">{{ t('trips.form.destination') }}</label>
      <input :id="ids.destination" v-model="form.destination" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('destination')" data-testid="trip-destination-input">
      <p v-if="message('destination')" class="tp-error" role="alert">{{ message('destination') }}</p>
    </div>

    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="ids.startDate" class="tp-label">{{ t('trips.form.startDate') }}</label>
        <input :id="ids.startDate" v-model="form.startDate" class="tp-input" type="date" :aria-invalid="!!message('startDate')" data-testid="trip-start">
        <p v-if="message('startDate')" class="tp-error" role="alert" data-testid="error-start">{{ message('startDate') }}</p>
      </div>
      <div class="tp-field">
        <label :for="ids.endDate" class="tp-label">{{ t('trips.form.endDate') }}</label>
        <input :id="ids.endDate" v-model="form.endDate" class="tp-input" type="date" :min="form.startDate || undefined" :aria-invalid="!!message('endDate')" data-testid="trip-end">
        <p v-if="message('endDate')" class="tp-error" role="alert" data-testid="error-end">{{ message('endDate') }}</p>
      </div>
    </div>
    <p class="tp-hint">{{ t('trips.form.datesHint') }}</p>

    <div class="tp-field">
      <label :for="ids.description" class="tp-label">{{ t('trips.form.description') }}</label>
      <textarea :id="ids.description" v-model="form.description" class="tp-input tp-input--area" rows="3" maxlength="1000" :aria-invalid="!!message('description')" />
      <p v-if="message('description')" class="tp-error" role="alert">{{ message('description') }}</p>
    </div>

    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="ids.budget" class="tp-label">{{ t('trips.form.budget') }}</label>
        <input :id="ids.budget" v-model="form.budget" class="tp-input" type="text" inputmode="decimal" autocomplete="off" :aria-invalid="!!message('budget')" data-testid="trip-budget">
        <p v-if="message('budget')" class="tp-error" role="alert" data-testid="error-budget">{{ message('budget') }}</p>
      </div>
      <div class="tp-field">
        <label :for="ids.currency" class="tp-label">{{ t('trips.form.currency') }}</label>
        <select :id="ids.currency" v-model="form.currency" class="tp-input" data-testid="trip-currency">
          <option v-for="code in supportedCurrencies" :key="code" :value="code">{{ code }}</option>
        </select>
      </div>
    </div>

    <fieldset v-if="canPickStatus" class="status">
      <legend class="tp-label">{{ t('trips.form.status') }}</legend>
      <div class="tp-chips">
        <button v-for="status in manualTripStatuses" :key="status" type="button" class="tp-chip" :aria-pressed="form.status === status" :data-testid="`status-${status}`" @click="form.status = status">
          {{ t(`trips.status.${status}`) }}
        </button>
      </div>
      <p class="tp-hint">{{ t('trips.form.statusHint') }}</p>
    </fieldset>

    <p v-if="failure" class="tp-error" role="alert" data-testid="form-error">{{ failure }}</p>
    <div class="tp-row">
      <BaseButton type="submit" :loading="busy" data-testid="submit-trip">{{ editing ? t('common.save') : t('trips.form.create') }}</BaseButton>
      <BaseButton v-if="editing" variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
      <NuxtLink v-else :to="`/spaces/${spaceId}/trips`" class="tp-tap">{{ t('common.cancel') }}</NuxtLink>
    </div>
  </form>
</template>

<style scoped>
.form { max-width: 640px; }
.status { border: 0; margin: 0; padding: 0; display: grid; gap: var(--space-2); min-width: 0; }
</style>
