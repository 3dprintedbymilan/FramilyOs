<script setup lang="ts">
import type { Booking, BookingFormErrors, BookingFormField, BookingFormState, Trip } from '~/utils/trips'
import {
  bookingIconPaths, bookingKinds, bookingStatuses, bookingToForm, buildBookingBody, emptyBookingForm, hasTripErrors, validateBookingForm,
} from '~/utils/trips'

const props = defineProps<{
  idPrefix: string
  trip: Trip
  booking?: Booking | null
  save: (body: ReturnType<typeof buildBookingBody>) => Promise<BookingFormErrors | null>
}>()
const emit = defineEmits<{ cancel: [] }>()

const { t } = useI18n()
const locale = useDateLocale()
const { name } = useAuthorText()
const form = reactive<BookingFormState>(props.booking ? bookingToForm(props.booking, locale.value) : emptyBookingForm(props.trip.currency))
const errors = ref<BookingFormErrors>({})
const serverErrors = ref<BookingFormErrors>({})
const busy = ref(false)

const id = (field: string) => `${props.idPrefix}-${field}`
const message = (slot: BookingFormField) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')
const order: BookingFormField[] = ['title', 'provider', 'confirmationCode', 'startsAt', 'endsAt', 'location', 'url', 'cost', 'notes']

onMounted(() => {
  document.getElementById(id('title'))?.focus()
})

async function submit() {
  if (busy.value) return
  serverErrors.value = {}
  errors.value = validateBookingForm(form, locale.value)
  const first = order.find((field) => errors.value[field])
  if (first) {
    document.getElementById(id(first))?.focus()
    return
  }
  busy.value = true
  try {
    const result = await props.save(buildBookingBody(form, locale.value))
    if (result && hasTripErrors(result)) serverErrors.value = result
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="tp-stack panel" novalidate :data-testid="booking ? 'edit-booking-form' : 'add-booking-form'" @submit.prevent="submit" @keydown.esc="emit('cancel')">
    <fieldset class="kinds">
      <legend class="tp-label">{{ t('trips.bookings.form.kind') }}</legend>
      <div class="tp-chips">
        <button v-for="kind in bookingKinds" :key="kind" type="button" class="tp-chip kind" :aria-pressed="form.kind === kind" :data-testid="`booking-kind-${kind}`" @click="form.kind = kind">
          <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="bookingIconPaths[kind]" /></svg>
          {{ t(`trips.bookings.kinds.${kind}`) }}
        </button>
      </div>
    </fieldset>

    <div class="tp-field">
      <label :for="id('title')" class="tp-label">{{ t('trips.bookings.form.title') }}</label>
      <input :id="id('title')" v-model="form.title" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('title')" :aria-describedby="message('title') ? id('title-error') : undefined" data-testid="booking-title">
      <p v-if="message('title')" :id="id('title-error')" class="tp-error" role="alert" data-testid="error-title">{{ message('title') }}</p>
    </div>

    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('provider')" class="tp-label">{{ t('trips.bookings.form.provider') }}</label>
        <input :id="id('provider')" v-model="form.provider" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('provider')" data-testid="booking-provider">
        <p v-if="message('provider')" class="tp-error" role="alert">{{ message('provider') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('status')" class="tp-label">{{ t('trips.bookings.form.status') }}</label>
        <select :id="id('status')" v-model="form.status" class="tp-input" data-testid="booking-status-select">
          <option v-for="status in bookingStatuses" :key="status" :value="status">{{ t(`trips.bookings.status.${status}`) }}</option>
        </select>
      </div>
    </div>

    <div class="tp-field">
      <label :for="id('confirmationCode')" class="tp-label">{{ t('trips.bookings.form.code') }}</label>
      <input :id="id('confirmationCode')" v-model="form.confirmationCode" class="tp-input" type="text" maxlength="40" autocomplete="off" autocapitalize="characters" :aria-invalid="!!message('confirmationCode')" data-testid="booking-code">
      <p class="tp-hint">{{ t('trips.bookings.form.codeHint') }}</p>
      <p v-if="message('confirmationCode')" class="tp-error" role="alert">{{ message('confirmationCode') }}</p>
    </div>

    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('startsAt')" class="tp-label">{{ t('trips.bookings.form.startsAt') }}</label>
        <input :id="id('startsAt')" v-model="form.startsAt" class="tp-input" type="datetime-local" :aria-invalid="!!message('startsAt')" data-testid="booking-start">
        <p v-if="message('startsAt')" class="tp-error" role="alert">{{ message('startsAt') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('endsAt')" class="tp-label">{{ t('trips.bookings.form.endsAt') }}</label>
        <input :id="id('endsAt')" v-model="form.endsAt" class="tp-input" type="datetime-local" :aria-invalid="!!message('endsAt')" data-testid="booking-end">
        <p v-if="message('endsAt')" class="tp-error" role="alert" data-testid="error-end">{{ message('endsAt') }}</p>
      </div>
    </div>

    <div class="tp-field">
      <label :for="id('location')" class="tp-label">{{ t('trips.bookings.form.location') }}</label>
      <input :id="id('location')" v-model="form.location" class="tp-input" type="text" maxlength="150" autocomplete="off" :aria-invalid="!!message('location')">
      <p v-if="message('location')" class="tp-error" role="alert">{{ message('location') }}</p>
    </div>

    <div class="tp-field">
      <label :for="id('url')" class="tp-label">{{ t('trips.bookings.form.url') }}</label>
      <input :id="id('url')" v-model="form.url" class="tp-input" type="url" inputmode="url" autocomplete="off" :aria-invalid="!!message('url')">
      <p v-if="message('url')" class="tp-error" role="alert">{{ message('url') }}</p>
    </div>

    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('cost')" class="tp-label">{{ t('trips.bookings.form.cost', { currency: trip.currency }) }}</label>
        <input :id="id('cost')" v-model="form.cost" class="tp-input" type="text" inputmode="decimal" autocomplete="off" :aria-invalid="!!message('cost')" data-testid="booking-cost">
        <p v-if="message('cost')" class="tp-error" role="alert" data-testid="error-cost">{{ message('cost') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('paidBy')" class="tp-label">{{ t('trips.bookings.form.paidBy') }}</label>
        <select :id="id('paidBy')" v-model="form.paidByUserId" class="tp-input" data-testid="booking-paid-by">
          <option value="">{{ t('trips.bookings.form.nobody') }}</option>
          <option v-for="person in trip.participants.filter((entry) => entry.userId)" :key="person.userId!" :value="person.userId!">{{ name(person) }}</option>
        </select>
      </div>
    </div>

    <div class="tp-field">
      <label :for="id('notes')" class="tp-label">{{ t('trips.bookings.form.notes') }}</label>
      <textarea :id="id('notes')" v-model="form.notes" class="tp-input tp-input--area" rows="2" maxlength="1000" :aria-invalid="!!message('notes')" />
      <p v-if="message('notes')" class="tp-error" role="alert">{{ message('notes') }}</p>
    </div>

    <div class="tp-row">
      <BaseButton type="submit" :loading="busy" data-testid="save-booking">{{ booking ? t('common.save') : t('trips.bookings.add') }}</BaseButton>
      <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.panel { padding: var(--space-3); background: var(--surface-2); border: 1px solid var(--border); border-radius: var(--radius-md); }
.kinds { border: 0; margin: 0; padding: 0; min-width: 0; display: grid; gap: var(--space-2); }
.kind { display: inline-flex; align-items: center; gap: var(--space-2); }
</style>
