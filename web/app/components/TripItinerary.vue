<script setup lang="ts">
import type { ItineraryDay, ItineraryFormErrors, ItineraryItem, Trip } from '~/utils/trips'
import {
  hasTripErrors, isParticipant, itemTimes, itineraryIconPaths, maxItineraryItems, mapItineraryServerFields, mergeDays, sortDayItems, tripDayKeys, tripErrorKey,
} from '~/utils/trips'
import { moveBefore, moveWithin, safeHttpsUrl, hostOf, isDateKey } from '~/utils/lists'

const props = defineProps<{ spaceId: string, trip: Trip }>()
const emit = defineEmits<{ changed: [] }>()

const { t } = useI18n()
const locale = useDateLocale()
const { meId } = useAuthorText()
const tripsApi = useTripsApi(props.spaceId)

const received = ref<ItineraryDay[]>([])
const extraDays = ref<string[]>([])
const loading = ref(true)
const failed = ref(false)
const error = ref('')
const announcement = ref('')
const addingDay = ref<string | null>(null)
const editingId = ref<string | null>(null)
const draggingId = ref<string | null>(null)
const confirmingId = ref<string | null>(null)
const busyIds = ref<Set<string>>(new Set())
const newDay = ref('')
const newDayError = ref('')

const range = computed(() => ({ startDate: props.trip.startDate, endDate: props.trip.endDate }))
const days = computed(() => mergeDays([...tripDayKeys(props.trip.startDate, props.trip.endDate), ...extraDays.value], received.value))
const total = computed(() => received.value.reduce((sum, day) => sum + day.items.length, 0))
const canEdit = computed(() => isParticipant(props.trip, meId.value) && props.trip.status !== 'Cancelled')
const full = computed(() => total.value >= maxItineraryItems)
const hasDates = computed(() => !!props.trip.startDate && !!props.trip.endDate)

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

function fail(caught: unknown, fallback: string) {
  error.value = t(tripErrorKey(toApiError(caught), fallback))
}

async function load() {
  loading.value = true
  failed.value = false
  try {
    received.value = (await tripsApi.itinerary(props.trip.id)).days ?? []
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
    received.value = (await tripsApi.itinerary(props.trip.id)).days ?? []
  }
  catch { /* keep what is on screen */ }
  emit('changed')
}

onMounted(() => {
  void load()
})

const dayLabel = (key: string) => formatDayHeading(key, locale.value)
const dayNumber = (key: string) => (props.trip.startDate ? daysBetween(props.trip.startDate, key) + 1 : 0)

function startAdd(day: string) {
  editingId.value = null
  addingDay.value = day
}

async function saveNew(body: Record<string, unknown>): Promise<ItineraryFormErrors | null> {
  error.value = ''
  try {
    const created = await tripsApi.addItem(props.trip.id, body)
    addingDay.value = null
    await silentReload()
    say(t('trips.itinerary.announceAdded', { item: created.title }))
    return null
  }
  catch (caught) {
    const apiError = toApiError(caught)
    const mapped = mapItineraryServerFields(apiError.fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'trips.errors.itemSaveFailed')
    return {}
  }
}

async function saveEdit(item: ItineraryItem, body: Record<string, unknown>): Promise<ItineraryFormErrors | null> {
  error.value = ''
  try {
    await tripsApi.updateItem(props.trip.id, item.id, body)
    editingId.value = null
    await silentReload()
    say(t('trips.itinerary.announceSaved', { item: String(body.title) }))
    return null
  }
  catch (caught) {
    const mapped = mapItineraryServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'trips.errors.itemSaveFailed')
    return {}
  }
}

async function removeItem(item: ItineraryItem) {
  confirmingId.value = null
  error.value = ''
  busyIds.value = new Set(busyIds.value).add(item.id)
  try {
    await tripsApi.removeItem(props.trip.id, item.id)
    received.value = received.value.map((day) => ({ ...day, items: day.items.filter((entry) => entry.id !== item.id) }))
    say(t('trips.itinerary.announceDeleted', { item: item.title }))
    emit('changed')
  }
  catch (caught) {
    fail(caught, 'trips.errors.itemDeleteFailed')
  }
  finally {
    const next = new Set(busyIds.value)
    next.delete(item.id)
    busyIds.value = next
  }
}

/* ---------- reorder ---------- */

async function applyOrder(day: string, order: string[] | null, moved: string) {
  if (!order) return
  error.value = ''
  const before = received.value
  const target = before.find((entry) => entry.day === day)
  if (!target) return
  const byId = new Map(target.items.map((item) => [item.id, item]))
  const next = order.flatMap((id, position) => (byId.has(id) ? [{ ...byId.get(id)!, position }] : []))
  received.value = before.map((entry) => (entry.day === day ? { ...entry, items: next } : entry))
  const item = byId.get(moved)
  if (item) say(t('trips.itinerary.announceMoved', { item: item.title, position: order.indexOf(moved) + 1, total: order.length }))
  try {
    await tripsApi.reorder(props.trip.id, day, order)
    void nextTick(() => {
      const buttons = [...document.querySelectorAll<HTMLButtonElement>(`[data-item-id="${moved}"] [data-testid="move-up"], [data-item-id="${moved}"] [data-testid="move-down"]`)]
      buttons.find((button) => !button.disabled)?.focus()
    })
  }
  catch (caught) {
    received.value = before
    fail(caught, 'trips.errors.reorderFailed')
    if ([400, 409].includes(toApiError(caught).status)) await silentReload()
  }
}

function move(day: ItineraryDay, item: ItineraryItem, direction: -1 | 1) {
  const ids = sortDayItems(day.items).map((entry) => entry.id)
  void applyOrder(day.day, moveWithin(ids, ids, item.id, direction), item.id)
}

function dropOn(day: ItineraryDay, target: ItineraryItem) {
  const dragged = draggingId.value
  draggingId.value = null
  if (!dragged) return
  const ids = sortDayItems(day.items).map((entry) => entry.id)
  void applyOrder(day.day, moveBefore(ids, dragged, target.id), dragged)
}

function addDay() {
  newDayError.value = ''
  if (!isDateKey(newDay.value)) {
    newDayError.value = t('trips.itinerary.validation.dayInvalid')
    return
  }
  if (!extraDays.value.includes(newDay.value)) extraDays.value = [...extraDays.value, newDay.value]
  startAdd(newDay.value)
  newDay.value = ''
}
</script>

<template>
  <div class="tp-stack">
    <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
    <p v-if="error" class="tp-error" role="alert" data-testid="itinerary-error">{{ error }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('trips.itinerary.loadFailed')" @retry="load" /></BaseCard>
    <template v-else>
      <p v-if="!canEdit" class="tp-hint" data-testid="itinerary-readonly">{{ t('trips.itinerary.readOnly') }}</p>
      <p v-if="full" class="tp-hint">{{ t('trips.itinerary.full', { max: maxItineraryItems }) }}</p>

      <BaseCard v-if="!days.length" data-testid="itinerary-empty">
        <EmptyState :title="t('trips.itinerary.emptyTitle')" :hint="t(hasDates ? 'trips.itinerary.emptyHint' : 'trips.itinerary.noDatesHint')" />
      </BaseCard>

      <section v-for="day in days" :key="day.day" class="day" :aria-labelledby="`day-${day.day}`" data-testid="itinerary-day-section" :data-day="day.day">
        <h3 :id="`day-${day.day}`" class="day__title">
          <span v-if="dayNumber(day.day) > 0" class="day__number">{{ t('trips.itinerary.dayNumber', { n: dayNumber(day.day) }) }}</span>
          {{ dayLabel(day.day) }}
        </h3>

        <ul v-if="day.items.length" class="tp-list" data-testid="itinerary-items">
          <template v-for="(item, index) in sortDayItems(day.items)" :key="item.id">
            <li v-if="editingId === item.id" class="slot">
              <ItineraryItemForm :id-prefix="`edit-${item.id}`" :day="item.day" :item="item" :range="range" :save="(body) => saveEdit(item, body)" @cancel="editingId = null" />
            </li>
            <li
              v-else
              class="item"
              :class="{ 'item--over': draggingId && draggingId !== item.id }"
              :draggable="canEdit && day.items.length > 1"
              data-testid="itinerary-item"
              :data-item-id="item.id"
              @dragstart="draggingId = item.id"
              @dragover.prevent
              @drop.prevent="dropOn(day, item)"
              @dragend="draggingId = null"
            >
              <svg class="tp-icon" viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="itineraryIconPaths[item.kind]" /></svg>
              <div class="item__body">
                <p class="item__kind">{{ t(`trips.itinerary.kinds.${item.kind}`) }}<template v-if="itemTimes(item)"> · <span data-testid="itinerary-time">{{ itemTimes(item) }}</span></template></p>
                <p class="item__title tp-wrap" data-testid="itinerary-item-title">{{ item.title }}</p>
                <p v-if="item.location" class="item__meta tp-wrap">{{ item.location }}</p>
                <p v-if="item.notes" class="item__meta tp-wrap">{{ item.notes }}</p>
                <a v-if="safeHttpsUrl(item.url)" :href="safeHttpsUrl(item.url)!" target="_blank" rel="noopener noreferrer" class="item__link">{{ t('trips.itinerary.openLink', { host: hostOf(item.url!) }) }}<span class="visually-hidden"> {{ t('trips.itinerary.newTab') }}</span></a>
                <div v-if="canEdit" class="tp-row actions">
                  <template v-if="day.items.length > 1">
                    <BaseButton variant="ghost" :disabled="index === 0 || busyIds.has(item.id)" :aria-label="t('trips.itinerary.moveUpLabel', { item: item.title })" data-testid="move-up" @click="move(day, item, -1)">{{ t('trips.itinerary.moveUp') }}</BaseButton>
                    <BaseButton variant="ghost" :disabled="index === day.items.length - 1 || busyIds.has(item.id)" :aria-label="t('trips.itinerary.moveDownLabel', { item: item.title })" data-testid="move-down" @click="move(day, item, 1)">{{ t('trips.itinerary.moveDown') }}</BaseButton>
                  </template>
                  <BaseButton variant="ghost" :aria-label="t('trips.itinerary.editLabel', { item: item.title })" data-testid="edit-itinerary-item" @click="editingId = item.id; addingDay = null">{{ t('common.edit') }}</BaseButton>
                  <BaseButton v-if="confirmingId !== item.id" variant="ghost" :aria-label="t('trips.itinerary.deleteLabel', { item: item.title })" data-testid="delete-itinerary-item" @click="confirmingId = item.id">{{ t('common.delete') }}</BaseButton>
                  <template v-else>
                    <BaseButton variant="secondary" :aria-label="t('trips.itinerary.confirmDeleteLabel', { item: item.title })" data-testid="confirm-delete-itinerary-item" @click="removeItem(item)">{{ t('trips.itinerary.confirmDelete') }}</BaseButton>
                    <BaseButton variant="ghost" @click="confirmingId = null">{{ t('common.cancel') }}</BaseButton>
                  </template>
                </div>
              </div>
            </li>
          </template>
        </ul>
        <p v-else class="tp-hint" data-testid="day-empty">{{ t('trips.itinerary.dayEmpty') }}</p>

        <ItineraryItemForm v-if="addingDay === day.day" :id-prefix="`add-${day.day}`" :day="day.day" :range="range" :save="saveNew" @cancel="addingDay = null" />
        <BaseButton v-else-if="canEdit && !full" variant="secondary" class="day__add" :aria-label="t('trips.itinerary.addToDay', { day: dayLabel(day.day) })" data-testid="add-to-day" @click="startAdd(day.day)">{{ t('trips.itinerary.addItem') }}</BaseButton>
      </section>

      <form v-if="canEdit && !hasDates" class="tp-row add-day" novalidate data-testid="add-day-form" @submit.prevent="addDay">
        <div class="tp-field grow">
          <label for="new-day" class="tp-label">{{ t('trips.itinerary.newDay') }}</label>
          <input id="new-day" v-model="newDay" class="tp-input" type="date" :aria-invalid="!!newDayError" data-testid="new-day">
          <p v-if="newDayError" class="tp-error" role="alert">{{ newDayError }}</p>
        </div>
        <BaseButton type="submit" variant="secondary" data-testid="add-day">{{ t('trips.itinerary.addDay') }}</BaseButton>
      </form>
    </template>
  </div>
</template>

<style scoped>
.day { display: grid; gap: var(--space-3); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-lg); min-width: 0; }
.day__title { margin: 0; font-size: 1rem; }
.day__number { display: inline-block; margin-right: var(--space-2); padding: 2px var(--space-2); border-radius: 999px; background: var(--surface-2); border: 1px solid var(--border); font-size: 0.8rem; }
.day__add { justify-self: start; }
.item { display: flex; gap: var(--space-3); padding: var(--space-3); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface); min-width: 0; }
.item--over { outline: 2px dashed var(--accent); outline-offset: -2px; }
.item__body { display: grid; gap: 2px; min-width: 0; flex: 1 1 auto; }
.item__kind { margin: 0; font-size: 0.75rem; font-weight: 700; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted); }
.item__title { margin: 0; font-weight: 700; }
.item__meta { margin: 0; color: var(--text-muted); white-space: pre-line; }
.item__link { display: inline-flex; align-items: center; min-height: 44px; overflow-wrap: anywhere; }
.actions { margin-top: var(--space-1); gap: var(--space-1); }
.slot { list-style: none; }
.add-day { align-items: flex-end; }
.grow { flex: 1 1 200px; }
</style>
