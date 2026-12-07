<script setup lang="ts">
import type { Trip } from '~/utils/trips'
import { formatDateRange, isParticipant, tripCountdown, tripErrorKey, tripLength } from '~/utils/trips'
import type { SpaceMember } from '~/utils/spaces'
import { formatMoney } from '~/utils/money'

const props = defineProps<{ spaceId: string, trip: Trip }>()
const emit = defineEmits<{ updated: [trip: Trip], deleted: [] }>()

const { t } = useI18n()
const locale = useDateLocale()
const { meId, who } = useAuthorText()
const tripsApi = useTripsApi(props.spaceId)

const editing = ref(false)
const confirming = ref<'cancel' | 'delete' | null>(null)
const busy = ref(false)
const error = ref('')
const announcement = ref('')
const members = ref<SpaceMember[]>([])
const addUserId = ref('')

const range = computed(() => formatDateRange(props.trip.startDate, props.trip.endDate, locale.value))
const countdown = computed(() => tripCountdown(props.trip, todayKey()))
const days = computed(() => tripLength(props.trip))
const joined = computed(() => isParticipant(props.trip, meId.value))
const cancelled = computed(() => props.trip.status === 'Cancelled')
const candidates = computed(() => members.value.filter((member) => !props.trip.participants.some((person) => person.userId === member.userId)))
const countdownText = computed(() => {
  const value = countdown.value
  switch (value.kind) {
    case 'until': return t('trips.countdown.until', { n: value.days }, value.days)
    case 'today': return t('trips.countdown.today')
    case 'ongoing': return t('trips.countdown.ongoing', { day: value.day, total: value.total })
    case 'ended': return t('trips.countdown.ended', { n: value.days }, value.days)
    default: return t('trips.noDates')
  }
})

onMounted(() => {
  if (props.trip.canManage) {
    void tripsApi.members().then((result) => {
      members.value = result
    }).catch(() => {})
  }
})

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

async function run(work: () => Promise<void>, fallback: string) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    await work()
  }
  catch (caught) {
    error.value = t(tripErrorKey(toApiError(caught), fallback))
  }
  finally {
    busy.value = false
  }
}

const reload = async () => {
  emit('updated', await tripsApi.get(props.trip.id))
}

const join = () => run(async () => {
  await tripsApi.join(props.trip.id, meId.value ?? '')
  await reload()
  say(t('trips.participants.announceJoined'))
}, 'trips.errors.participantFailed')

const leave = () => run(async () => {
  await tripsApi.leave(props.trip.id, meId.value ?? '')
  await reload()
  say(t('trips.participants.announceLeft'))
}, 'trips.errors.participantFailed')

const add = () => run(async () => {
  if (!addUserId.value) return
  await tripsApi.join(props.trip.id, addUserId.value)
  addUserId.value = ''
  await reload()
  say(t('trips.participants.announceAdded'))
}, 'trips.errors.participantFailed')

const remove = (userId: string) => run(async () => {
  await tripsApi.leave(props.trip.id, userId)
  await reload()
  say(t('trips.participants.announceRemoved'))
}, 'trips.errors.participantFailed')

const cancelTrip = () => run(async () => {
  confirming.value = null
  emit('updated', await tripsApi.cancel(props.trip.id))
  say(t('trips.announceCancelled'))
}, 'trips.errors.cancelFailed')

const deleteTrip = () => run(async () => {
  await tripsApi.remove(props.trip.id)
  emit('deleted')
}, 'trips.errors.deleteFailed')

function onSaved(next: Trip) {
  editing.value = false
  emit('updated', next)
  say(t('trips.announceSaved'))
}
</script>

<template>
  <div class="tp-stack">
    <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>

    <BaseCard v-if="editing">
      <TripForm :space-id="spaceId" :trip="trip" @saved="onSaved" @cancel="editing = false" />
    </BaseCard>

    <BaseCard v-else>
      <dl class="facts">
        <div><dt>{{ t('trips.overview.dates') }}</dt><dd data-testid="overview-dates">{{ range || t('trips.noDates') }}<template v-if="days"> ({{ t('trips.overview.days', { n: days }, days) }})</template></dd></div>
        <div><dt>{{ t('trips.overview.countdown') }}</dt><dd data-testid="overview-countdown">{{ countdownText }}</dd></div>
        <div v-if="trip.destination"><dt>{{ t('trips.overview.destination') }}</dt><dd class="tp-wrap">{{ trip.destination }}</dd></div>
        <div v-if="trip.budgetCents !== null"><dt>{{ t('trips.overview.budget') }}</dt><dd>{{ formatMoney(trip.budgetCents, trip.currency, locale) }}</dd></div>
      </dl>
      <p v-if="trip.description" class="description tp-wrap" data-testid="trip-description">{{ trip.description }}</p>
      <div v-if="trip.canManage || joined" class="tp-row">
        <BaseButton v-if="trip.canManage || joined" variant="secondary" data-testid="edit-trip" @click="editing = true">{{ t('common.edit') }}</BaseButton>
      </div>
    </BaseCard>

    <BaseCard>
      <h3 class="section">{{ t('trips.overview.stats') }}</h3>
      <ul class="stats" data-testid="trip-stats">
        <li><strong>{{ trip.counts.itineraryItems }}</strong> {{ t('trips.overview.statItinerary', trip.counts.itineraryItems) }}</li>
        <li><strong>{{ trip.counts.bookings }}</strong> {{ t('trips.overview.statBookings', trip.counts.bookings) }}</li>
        <li><strong>{{ trip.counts.packedItems }}/{{ trip.counts.packingItems }}</strong> {{ t('trips.overview.statPacked') }}</li>
        <li><strong>{{ formatMoney(trip.spentCents, trip.currency, locale) }}</strong> {{ t('trips.overview.statSpent') }}</li>
      </ul>
    </BaseCard>

    <BaseCard>
      <h3 class="section">{{ t('trips.participants.title') }}</h3>
      <ul class="tp-list" data-testid="participants">
        <li v-for="(person, index) in trip.participants" :key="person.userId ?? `p${index}`" class="person" data-testid="participant">
          <MemberAvatar :name="who(person)" />
          <span class="tp-wrap">{{ who(person) }}</span>
          <BaseButton v-if="trip.canManage && person.userId && person.userId !== meId" variant="ghost" :disabled="busy" :aria-label="t('trips.participants.remove', { name: who(person) })" data-testid="remove-participant" @click="remove(person.userId)">{{ t('trips.participants.removeShort') }}</BaseButton>
        </li>
      </ul>
      <p v-if="!trip.participants.length" class="tp-muted">{{ t('trips.participants.none') }}</p>
      <div class="tp-row actions">
        <BaseButton v-if="!joined && !cancelled" :loading="busy" data-testid="join-trip" @click="join">{{ t('trips.participants.join') }}</BaseButton>
        <BaseButton v-else-if="joined" variant="secondary" :disabled="busy" data-testid="leave-trip" @click="leave">{{ t('trips.participants.leave') }}</BaseButton>
      </div>
      <form v-if="trip.canManage && candidates.length" class="tp-row add" data-testid="add-participant-form" @submit.prevent="add">
        <div class="tp-field grow">
          <label for="add-participant" class="tp-label">{{ t('trips.participants.addLabel') }}</label>
          <select id="add-participant" v-model="addUserId" class="tp-input" data-testid="add-participant">
            <option value="">{{ t('trips.participants.choose') }}</option>
            <option v-for="member in candidates" :key="member.userId" :value="member.userId">{{ member.displayName }}</option>
          </select>
        </div>
        <BaseButton type="submit" variant="secondary" :disabled="busy || !addUserId" data-testid="add-participant-submit">{{ t('trips.participants.add') }}</BaseButton>
      </form>
    </BaseCard>

    <p v-if="error" class="tp-error" role="alert" data-testid="trip-error">{{ error }}</p>

    <BaseCard v-if="trip.canManage">
      <h3 class="section">{{ t('trips.danger.title') }}</h3>
      <div v-if="confirming" class="tp-confirm" role="alertdialog" :aria-label="t(`trips.danger.${confirming}Title`)" :data-testid="`${confirming}-confirm`">
        <p>{{ t(`trips.danger.${confirming}Confirm`, { name: trip.name }) }}</p>
        <div class="tp-row">
          <BaseButton variant="secondary" :loading="busy" :data-testid="`confirm-${confirming}`" @click="confirming === 'cancel' ? cancelTrip() : deleteTrip()">{{ t(`trips.danger.${confirming}Action`) }}</BaseButton>
          <BaseButton variant="ghost" @click="confirming = null">{{ t('common.cancel') }}</BaseButton>
        </div>
      </div>
      <div v-else class="tp-row">
        <BaseButton v-if="!cancelled" variant="secondary" data-testid="cancel-trip" @click="confirming = 'cancel'">{{ t('trips.danger.cancelAction') }}</BaseButton>
        <BaseButton variant="ghost" data-testid="delete-trip" @click="confirming = 'delete'">{{ t('common.delete') }}</BaseButton>
      </div>
    </BaseCard>
  </div>
</template>

<style scoped>
.facts { display: grid; gap: var(--space-3); margin: 0 0 var(--space-3); }
.facts dt { color: var(--text-muted); font-size: 0.85rem; }
.facts dd { margin: 0; font-weight: 600; }
.description { margin: 0 0 var(--space-3); white-space: pre-line; }
.section { margin: 0 0 var(--space-3); font-size: 1rem; }
.stats { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-2); grid-template-columns: repeat(2, minmax(0, 1fr)); }
.person { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; }
.actions { margin-top: var(--space-3); }
.add { align-items: flex-end; margin-top: var(--space-3); }
.grow { flex: 1 1 200px; }
</style>
