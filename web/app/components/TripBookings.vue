<script setup lang="ts">
import type { Booking, BookingFormErrors, Trip } from '~/utils/trips'
import {
  bookingCostText, bookingIconPaths, formatBookingWhen, hasTripErrors, isParticipant, mapBookingServerFields, maskCode, tripErrorKey,
} from '~/utils/trips'
import { hostOf, safeHttpsUrl } from '~/utils/lists'

const props = defineProps<{ spaceId: string, trip: Trip }>()
const emit = defineEmits<{ changed: [] }>()

const { t } = useI18n()
const locale = useDateLocale()
const { meId, who } = useAuthorText()
const tripsApi = useTripsApi(props.spaceId)

const bookings = ref<Booking[]>([])
const loading = ref(true)
const failed = ref(false)
const error = ref('')
const announcement = ref('')
const adding = ref(false)
const editingId = ref<string | null>(null)
const confirmingId = ref<string | null>(null)
const sharingId = ref<string | null>(null)
const busyIds = ref<Set<string>>(new Set())
const revealed = ref<Set<string>>(new Set())

const canEdit = computed(() => isParticipant(props.trip, meId.value) && props.trip.status !== 'Cancelled')

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

function fail(caught: unknown, fallback: string) {
  error.value = t(tripErrorKey(toApiError(caught), fallback))
}

const unwrap = (raw: Booking[] | { items: Booking[] } | null | undefined) => (Array.isArray(raw) ? raw : raw?.items ?? [])

async function load() {
  loading.value = true
  failed.value = false
  try {
    bookings.value = unwrap(await tripsApi.bookings(props.trip.id))
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function silentReload() {
  try {
    bookings.value = unwrap(await tripsApi.bookings(props.trip.id))
  }
  catch { /* keep what is on screen */ }
  emit('changed')
}

onMounted(() => {
  void load()
})

function withBusy<T>(id: string, work: () => Promise<T>): Promise<T> {
  busyIds.value = new Set(busyIds.value).add(id)
  return work().finally(() => {
    const next = new Set(busyIds.value)
    next.delete(id)
    busyIds.value = next
  })
}

async function saveNew(body: Record<string, unknown>): Promise<BookingFormErrors | null> {
  error.value = ''
  try {
    const created = await tripsApi.addBooking(props.trip.id, body)
    adding.value = false
    await silentReload()
    say(t('trips.bookings.announceAdded', { item: created.title }))
    return null
  }
  catch (caught) {
    const mapped = mapBookingServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'trips.errors.bookingSaveFailed')
    return {}
  }
}

async function saveEdit(booking: Booking, body: Record<string, unknown>): Promise<BookingFormErrors | null> {
  error.value = ''
  try {
    await tripsApi.updateBooking(props.trip.id, booking.id, body)
    editingId.value = null
    await silentReload()
    say(t('trips.bookings.announceSaved', { item: String(body.title) }))
    return null
  }
  catch (caught) {
    const mapped = mapBookingServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'trips.errors.bookingSaveFailed')
    return {}
  }
}

async function remove(booking: Booking) {
  confirmingId.value = null
  error.value = ''
  try {
    await withBusy(booking.id, () => tripsApi.removeBooking(props.trip.id, booking.id))
    bookings.value = bookings.value.filter((entry) => entry.id !== booking.id)
    say(t('trips.bookings.announceDeleted', { item: booking.title }))
    emit('changed')
  }
  catch (caught) {
    fail(caught, 'trips.errors.bookingDeleteFailed')
  }
}

async function share(booking: Booking) {
  sharingId.value = null
  error.value = ''
  try {
    await withBusy(booking.id, () => tripsApi.shareExpense(props.trip.id, booking.id))
    await silentReload()
    say(t('trips.bookings.announceShared', { item: booking.title }))
  }
  catch (caught) {
    fail(caught, 'trips.errors.shareFailed')
    if (toApiError(caught).code === 'already_shared') await silentReload()
  }
}

function toggleReveal(booking: Booking) {
  const next = new Set(revealed.value)
  if (next.has(booking.id)) next.delete(booking.id)
  else next.add(booking.id)
  revealed.value = next
}

const when = (booking: Booking) => formatBookingWhen(booking, locale.value)
const tone = (booking: Booking) => (booking.status === 'Booked' ? 'success' : booking.status === 'Cancelled' ? 'danger' : 'neutral')
const canShare = (booking: Booking) => canEdit.value && booking.costCents !== null && booking.costCents > 0 && !booking.sharedExpenseId && booking.status !== 'Cancelled'
</script>

<template>
  <div class="tp-stack">
    <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
    <p v-if="error" class="tp-error" role="alert" data-testid="bookings-error">{{ error }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('trips.bookings.loadFailed')" @retry="load" /></BaseCard>
    <template v-else>
      <div class="tp-row tp-row--between">
        <h3 class="title">{{ t('trips.bookings.title') }}</h3>
        <BaseButton v-if="canEdit && !adding" data-testid="add-booking" @click="adding = true; editingId = null">{{ t('trips.bookings.addBooking') }}</BaseButton>
      </div>
      <p v-if="!canEdit" class="tp-hint" data-testid="bookings-readonly">{{ t('trips.bookings.readOnly') }}</p>

      <BookingForm v-if="adding" id-prefix="add-booking" :trip="trip" :save="saveNew" @cancel="adding = false" />

      <BaseCard v-if="!bookings.length && !adding" data-testid="bookings-empty">
        <EmptyState :title="t('trips.bookings.emptyTitle')" :hint="t('trips.bookings.emptyHint')" />
      </BaseCard>

      <ul v-if="bookings.length" class="tp-list" data-testid="booking-list">
        <template v-for="booking in bookings" :key="booking.id">
          <li v-if="editingId === booking.id" class="slot">
            <BookingForm :id-prefix="`edit-${booking.id}`" :trip="trip" :booking="booking" :save="(body) => saveEdit(booking, body)" @cancel="editingId = null" />
          </li>
          <li v-else class="booking" data-testid="booking" :data-booking-id="booking.id">
            <svg class="tp-icon" viewBox="0 0 24 24" width="24" height="24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="bookingIconPaths[booking.kind]" /></svg>
            <div class="booking__body">
              <p class="booking__kind">{{ t(`trips.bookings.kinds.${booking.kind}`) }}</p>
              <p class="booking__title tp-wrap" data-testid="booking-title-text">{{ booking.title }}</p>
              <p class="tp-row booking__badges">
                <StatusBadge :tone="tone(booking)" data-testid="booking-status">{{ t(`trips.bookings.status.${booking.status}`) }}</StatusBadge>
                <StatusBadge v-if="booking.sharedExpenseId" data-testid="booking-shared">{{ t('trips.bookings.sharedBadge') }}</StatusBadge>
              </p>
              <p v-if="booking.provider" class="booking__meta tp-wrap">{{ booking.provider }}</p>
              <p v-if="when(booking)" class="booking__meta" data-testid="booking-when">{{ when(booking) }}</p>
              <p v-if="booking.location" class="booking__meta tp-wrap">{{ booking.location }}</p>
              <p v-if="booking.costCents !== null" class="booking__meta" data-testid="booking-cost-text">
                {{ bookingCostText(booking, locale) }}<template v-if="booking.paidBy"> · {{ t('trips.bookings.paidBy', { name: who(booking.paidBy) }) }}</template>
              </p>
              <p v-if="booking.notes" class="booking__meta tp-wrap">{{ booking.notes }}</p>
              <a v-if="safeHttpsUrl(booking.url)" :href="safeHttpsUrl(booking.url)!" target="_blank" rel="noopener noreferrer" class="booking__link">{{ t('trips.itinerary.openLink', { host: hostOf(booking.url!) }) }}<span class="visually-hidden"> {{ t('trips.itinerary.newTab') }}</span></a>

              <div v-if="booking.confirmationCode" class="code" data-testid="booking-code-row">
                <span class="code__label">{{ t('trips.bookings.codeLabel') }}</span>
                <code class="code__value" data-testid="booking-code-value">{{ revealed.has(booking.id) ? booking.confirmationCode : maskCode(booking.confirmationCode) }}</code>
                <button type="button" class="tp-chip" :aria-pressed="revealed.has(booking.id)" :aria-label="t(revealed.has(booking.id) ? 'trips.bookings.hideCodeLabel' : 'trips.bookings.revealCodeLabel', { item: booking.title })" data-testid="reveal-code" @click="toggleReveal(booking)">
                  {{ revealed.has(booking.id) ? t('trips.bookings.hideCode') : t('trips.bookings.revealCode') }}
                </button>
              </div>
              <p v-else-if="!isParticipant(trip, meId)" class="tp-hint" data-testid="code-hidden-note">{{ t('trips.bookings.codeParticipantsOnly') }}</p>

              <div v-if="canEdit" class="tp-row actions">
                <BaseButton v-if="canShare(booking) && sharingId !== booking.id" variant="secondary" :disabled="busyIds.has(booking.id)" :aria-label="t('trips.bookings.shareLabel', { item: booking.title })" data-testid="share-booking" @click="sharingId = booking.id">{{ t('trips.bookings.share') }}</BaseButton>
                <template v-if="sharingId === booking.id">
                  <p class="tp-hint share-note" data-testid="share-confirm-text">{{ t('trips.bookings.shareConfirm', { amount: bookingCostText(booking, locale), n: trip.participants.length }) }}</p>
                  <BaseButton variant="secondary" :loading="busyIds.has(booking.id)" data-testid="confirm-share" @click="share(booking)">{{ t('trips.bookings.shareAction') }}</BaseButton>
                  <BaseButton variant="ghost" @click="sharingId = null">{{ t('common.cancel') }}</BaseButton>
                </template>
                <NuxtLink v-if="booking.sharedExpenseId" :to="`/spaces/${spaceId}/expenses`" class="tp-tap" data-testid="open-expense">{{ t('trips.bookings.openExpense') }}</NuxtLink>
                <BaseButton variant="ghost" :aria-label="t('trips.itinerary.editLabel', { item: booking.title })" data-testid="edit-booking" @click="editingId = booking.id; adding = false">{{ t('common.edit') }}</BaseButton>
                <BaseButton v-if="confirmingId !== booking.id" variant="ghost" :aria-label="t('trips.itinerary.deleteLabel', { item: booking.title })" data-testid="delete-booking" @click="confirmingId = booking.id">{{ t('common.delete') }}</BaseButton>
                <template v-else>
                  <BaseButton variant="secondary" :aria-label="t('trips.itinerary.confirmDeleteLabel', { item: booking.title })" data-testid="confirm-delete-booking" @click="remove(booking)">{{ t('trips.itinerary.confirmDelete') }}</BaseButton>
                  <BaseButton variant="ghost" @click="confirmingId = null">{{ t('common.cancel') }}</BaseButton>
                </template>
              </div>
            </div>
          </li>
        </template>
      </ul>
    </template>
  </div>
</template>

<style scoped>
.title { margin: 0; font-size: 1.1rem; }
.slot { list-style: none; }
.booking { display: flex; gap: var(--space-3); padding: var(--space-3); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-md); min-width: 0; }
.booking__body { display: grid; gap: 2px; min-width: 0; flex: 1 1 auto; }
.booking__kind { margin: 0; font-size: 0.75rem; font-weight: 700; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted); }
.booking__title { margin: 0; font-weight: 700; }
.booking__badges { margin: var(--space-1) 0; }
.booking__meta { margin: 0; color: var(--text-muted); white-space: pre-line; }
.booking__link { display: inline-flex; align-items: center; min-height: 44px; overflow-wrap: anywhere; }
.code { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); margin-top: var(--space-2); }
.code__label { color: var(--text-muted); font-size: 0.85rem; }
.code__value { padding: 2px var(--space-2); border-radius: var(--radius-sm); background: var(--surface-2); border: 1px solid var(--border); letter-spacing: 0.05em; overflow-wrap: anywhere; }
.actions { margin-top: var(--space-1); gap: var(--space-1); }
.share-note { flex-basis: 100%; margin: 0; }
</style>
