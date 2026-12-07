<script setup lang="ts">
import type { ActFormErrors, Festival, FestivalAct, FestivalFormErrors, FestivalView, GroupRow } from '~/utils/festivals'
import {
  actDayKey, applyWant, formatActTime, clashNames, defaultDay, festivalErrorKey, filterActs, formatDayTab, groupByDay, joinNames, mapActServerFields, mapFestivalServerFields,
  maxActs, normalizeActs, normalizeGroup, scheduleDays, stagesOf, withLocalClashes,
} from '~/utils/festivals'
import { formatDateRange, hasTripErrors } from '~/utils/trips'
import { hostOf, safeHttpsUrl } from '~/utils/lists'
import type { SpaceRole } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, festivalId: string, myRole: SpaceRole }>()

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const locale = useDateLocale()
const { meId, who } = useAuthorText()
const api = useFestivalsApi(props.spaceId)
const today = todayKey()

const festival = ref<Festival | null>(null)
const acts = ref<FestivalAct[]>([])
const group = ref<GroupRow[]>([])
const loading = ref(true)
const failed = ref(false)
const notFound = ref(false)
const groupLoading = ref(false)
const groupFailed = ref(false)
const error = ref('')
const announcement = ref('')
const day = ref<string | null>(null)
const stage = ref<string | null>(null)
const busyIds = ref<Set<string>>(new Set())
const adding = ref(false)
const editingActId = ref<string | null>(null)
const editingFestival = ref(false)
const confirmingDelete = ref(false)

const view = computed<FestivalView>(() => (route.query.view === 'mine' || route.query.view === 'group' ? route.query.view : 'all'))
const days = computed(() => (festival.value ? scheduleDays(festival.value, acts.value) : []))
const stages = computed(() => stagesOf(acts.value))
const manager = computed(() => !!festival.value && (festival.value.createdBy.userId === meId.value || props.myRole !== 'Member'))
const visibleActs = computed(() => filterActs(acts.value, { day: day.value, stage: stage.value, view: view.value }))
const mineByDay = computed(() => groupByDay(visibleActs.value))
const myCount = computed(() => acts.value.filter((act) => act.wantedByMe).length)
const full = computed(() => acts.value.length >= maxActs)
const groupRows = computed(() => {
  const byAct = new Map(group.value.map((row) => [row.actId, row.users]))
  return visibleActs.value.map((act) => ({ act, users: byAct.get(act.id) ?? [] }))
})

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

function fail(caught: unknown, fallback: string) {
  error.value = t(festivalErrorKey(toApiError(caught), fallback))
}

async function load() {
  loading.value = true
  failed.value = false
  notFound.value = false
  try {
    const [found, schedule] = await Promise.all([api.get(props.festivalId), api.schedule(props.festivalId)])
    festival.value = found
    acts.value = normalizeActs(schedule)
    day.value = defaultDay(scheduleDays(found, acts.value), today)
  }
  catch (caught) {
    if (toApiError(caught).status === 404) notFound.value = true
    else failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function reloadSchedule() {
  try {
    const next = normalizeActs(await api.schedule(props.festivalId))
    acts.value = next
    if (festival.value) festival.value = { ...festival.value, acts: next.length, myActs: next.filter((act) => act.wantedByMe).length }
  }
  catch { /* keep what is on screen */ }
}

async function loadGroup() {
  groupLoading.value = true
  groupFailed.value = false
  try {
    group.value = normalizeGroup(await api.group(props.festivalId))
  }
  catch {
    groupFailed.value = true
  }
  finally {
    groupLoading.value = false
  }
}

onMounted(() => {
  void load()
  if (view.value === 'group') void loadGroup()
})

function setView(next: FestivalView) {
  void router.replace({ query: next === 'all' ? {} : { view: next } })
  if (next === 'group') void loadGroup()
}

/* ---------- wanting acts ---------- */

async function toggleWant(act: FestivalAct) {
  if (busyIds.value.has(act.id)) return
  error.value = ''
  const next = !act.wantedByMe
  const before = acts.value
  acts.value = applyWant(acts.value, act.id, next)
  const updated = acts.value.find((entry) => entry.id === act.id)
  const overlaps = next && updated ? joinNames(clashNames(updated, acts.value)) : ''
  say(next
    ? (overlaps ? t('festivals.announceWantedClash', { name: act.name, names: overlaps }) : t('festivals.announceWanted', { name: act.name }))
    : t('festivals.announceUnwanted', { name: act.name }))
  busyIds.value = new Set(busyIds.value).add(act.id)
  try {
    await (next ? api.want(props.festivalId, act.id) : api.unwant(props.festivalId, act.id))
    await reloadSchedule()
    if (view.value === 'group') void loadGroup()
  }
  catch (caught) {
    acts.value = before
    fail(caught, 'festivals.errors.wantFailed')
  }
  finally {
    const rest = new Set(busyIds.value)
    rest.delete(act.id)
    busyIds.value = rest
  }
}

/* ---------- acts ---------- */

async function saveNewAct(body: Record<string, unknown>): Promise<ActFormErrors | null> {
  error.value = ''
  try {
    await api.addAct(props.festivalId, body)
    adding.value = false
    await reloadSchedule()
    say(t('festivals.acts.announceAdded', { name: String(body.name) }))
    return null
  }
  catch (caught) {
    const mapped = mapActServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'festivals.errors.actSaveFailed')
    return {}
  }
}

async function saveAct(act: FestivalAct, body: Record<string, unknown>): Promise<ActFormErrors | null> {
  error.value = ''
  try {
    await api.updateAct(props.festivalId, act.id, body)
    editingActId.value = null
    await reloadSchedule()
    say(t('festivals.acts.announceSaved', { name: String(body.name) }))
    return null
  }
  catch (caught) {
    const mapped = mapActServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'festivals.errors.actSaveFailed')
    return {}
  }
}

async function removeAct(act: FestivalAct) {
  error.value = ''
  try {
    await api.removeAct(props.festivalId, act.id)
    acts.value = withLocalClashes(acts.value.filter((entry) => entry.id !== act.id))
    say(t('festivals.acts.announceDeleted', { name: act.name }))
    await reloadSchedule()
  }
  catch (caught) {
    fail(caught, 'festivals.errors.actDeleteFailed')
  }
}

/* ---------- festival ---------- */

async function saveFestival(body: Record<string, unknown>): Promise<FestivalFormErrors | null> {
  error.value = ''
  try {
    festival.value = await api.update(props.festivalId, body)
    editingFestival.value = false
    say(t('festivals.announceSaved'))
    return null
  }
  catch (caught) {
    const mapped = mapFestivalServerFields(toApiError(caught).fields)
    if (hasTripErrors(mapped)) return mapped
    fail(caught, 'festivals.errors.saveFailed')
    return {}
  }
}

async function deleteFestival() {
  error.value = ''
  try {
    await api.remove(props.festivalId)
    await router.push(`/spaces/${props.spaceId}/festivals`)
  }
  catch (caught) {
    confirmingDelete.value = false
    fail(caught, 'festivals.errors.deleteFailed')
  }
}

const dayTab = (key: string) => formatDayTab(key, locale.value)
const dayCount = (key: string) => acts.value.filter((act) => actDayKey(act) === key).length
</script>

<template>
  <div class="tp-stack">
    <NuxtLink :to="`/spaces/${spaceId}/festivals`" class="tp-tap back" data-testid="back-to-festivals">{{ t('festivals.backToFestivals') }}</NuxtLink>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="festival-not-found">
      <EmptyState :title="t('festivals.notFoundTitle')" :hint="t('festivals.notFoundHint')" />
    </BaseCard>
    <BaseCard v-else-if="failed || !festival"><ErrorState :message="t('festivals.loadFailed')" @retry="load" /></BaseCard>

    <template v-else>
      <header class="head">
        <h2 class="head__title tp-wrap" data-testid="festival-title">{{ festival.name }}</h2>
        <p v-if="festival.location" class="tp-wrap tp-muted head__line">{{ festival.location }}</p>
        <p class="head__line" data-testid="festival-dates">{{ formatDateRange(festival.startDate, festival.endDate, locale) }}</p>
        <p v-if="festival.notes" class="tp-wrap tp-muted head__line">{{ festival.notes }}</p>
        <a v-if="safeHttpsUrl(festival.url)" :href="safeHttpsUrl(festival.url)!" target="_blank" rel="noopener noreferrer" class="head__link">{{ t('trips.itinerary.openLink', { host: hostOf(festival.url!) }) }}<span class="visually-hidden"> {{ t('trips.itinerary.newTab') }}</span></a>
        <div v-if="manager" class="tp-row">
          <BaseButton variant="secondary" data-testid="edit-festival" @click="editingFestival = !editingFestival">{{ t('common.edit') }}</BaseButton>
          <BaseButton v-if="!confirmingDelete" variant="ghost" data-testid="delete-festival" @click="confirmingDelete = true">{{ t('common.delete') }}</BaseButton>
        </div>
        <div v-if="confirmingDelete" class="tp-confirm" role="alertdialog" :aria-label="t('festivals.deleteTitle')" data-testid="delete-festival-confirm">
          <p>{{ t('festivals.deleteConfirm', { name: festival.name }) }}</p>
          <div class="tp-row">
            <BaseButton variant="secondary" data-testid="confirm-delete-festival" @click="deleteFestival">{{ t('festivals.deleteAction') }}</BaseButton>
            <BaseButton variant="ghost" @click="confirmingDelete = false">{{ t('common.cancel') }}</BaseButton>
          </div>
        </div>
      </header>

      <BaseCard v-if="editingFestival">
        <FestivalForm id-prefix="edit-festival" :festival="festival" :save="saveFestival" @cancel="editingFestival = false" />
      </BaseCard>

      <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
      <p v-if="error" class="tp-error" role="alert" data-testid="festival-error">{{ error }}</p>

      <div class="tp-tabs" role="group" :aria-label="t('festivals.viewLabel')" data-testid="festival-views">
        <button type="button" class="tp-tab" :aria-pressed="view === 'all'" data-testid="view-all" @click="setView('all')">{{ t('festivals.views.all') }}</button>
        <button type="button" class="tp-tab" :aria-pressed="view === 'mine'" data-testid="view-mine" @click="setView('mine')">{{ t('festivals.views.mine') }} ({{ myCount }})</button>
        <button type="button" class="tp-tab" :aria-pressed="view === 'group'" data-testid="view-group" @click="setView('group')">{{ t('festivals.views.group') }}</button>
      </div>

      <div v-if="view !== 'mine' && days.length" class="tp-tabs days" role="group" :aria-label="t('festivals.dayLabel')" data-testid="day-tabs">
        <button v-for="key in days" :key="key" type="button" class="tp-tab day" :aria-pressed="day === key" :data-testid="`day-${key}`" @click="day = key">
          <span>{{ dayTab(key).weekday }}</span>
          <span class="day__date">{{ dayTab(key).date }}</span>
          <span class="visually-hidden">({{ t('festivals.dayActs', { n: dayCount(key) }, dayCount(key)) }})</span>
        </button>
      </div>

      <div v-if="stages.length" class="tp-chips" role="group" :aria-label="t('festivals.stageLabel')" data-testid="stage-filter">
        <button type="button" class="tp-chip" :aria-pressed="stage === null" data-testid="stage-all" @click="stage = null">{{ t('festivals.allStages') }}</button>
        <button v-for="name in stages" :key="name" type="button" class="tp-chip" :aria-pressed="stage === name" :data-testid="`stage-${name}`" @click="stage = stage === name ? null : name">{{ name }}</button>
      </div>

      <template v-if="view === 'group'">
        <LoadingState v-if="groupLoading" />
        <BaseCard v-else-if="groupFailed"><ErrorState :message="t('festivals.group.loadFailed')" @retry="loadGroup" /></BaseCard>
        <BaseCard v-else-if="!groupRows.length" data-testid="group-empty">
          <EmptyState :title="t('festivals.group.emptyTitle')" :hint="t('festivals.group.emptyHint')" />
        </BaseCard>
        <ul v-else class="tp-list" data-testid="group-list">
          <li v-for="row in groupRows" :key="row.act.id" class="group" data-testid="group-row" :data-act-id="row.act.id">
            <p class="group__time">{{ formatActTime(row.act, locale) }}<template v-if="row.act.stage"> · {{ row.act.stage }}</template></p>
            <p class="group__name tp-wrap">{{ row.act.name }}</p>
            <p v-if="row.users.length" class="group__people" data-testid="group-people">{{ t('festivals.group.going', { names: row.users.map((user) => who(user)).join(', ') }) }}</p>
            <p v-else class="tp-hint" data-testid="group-nobody">{{ t('festivals.group.nobody') }}</p>
          </li>
        </ul>
      </template>

      <template v-else-if="view === 'mine'">
        <BaseCard v-if="!mineByDay.length" data-testid="mine-empty">
          <EmptyState :title="t('festivals.mine.emptyTitle')" :hint="t('festivals.mine.emptyHint')" />
        </BaseCard>
        <section v-for="entry in mineByDay" :key="entry.day" class="daygroup" :aria-labelledby="`mine-${entry.day}`" data-testid="mine-day">
          <h3 :id="`mine-${entry.day}`" class="daygroup__title">{{ formatDayHeading(entry.day, locale) }}</h3>
          <ul class="tp-list">
            <FestivalActRow v-for="act in entry.acts" :key="act.id" :act="act" :acts="acts" :can-manage="false" :busy="busyIds.has(act.id)" @want="toggleWant(act)" />
          </ul>
        </section>
      </template>

      <template v-else>
        <BaseCard v-if="!visibleActs.length && !adding" data-testid="acts-empty">
          <EmptyState :title="t(acts.length ? 'festivals.acts.emptyDayTitle' : 'festivals.acts.emptyTitle')" :hint="t(acts.length ? 'festivals.acts.emptyDayHint' : 'festivals.acts.emptyHint')" />
        </BaseCard>
        <ul v-if="visibleActs.length" class="tp-list" data-testid="act-list">
          <template v-for="act in visibleActs" :key="act.id">
            <li v-if="editingActId === act.id" class="slot">
              <ActForm :id-prefix="`edit-${act.id}`" :day="actDayKey(act)" :stages="stages" :act="act" :save="(body) => saveAct(act, body)" @cancel="editingActId = null" />
            </li>
            <FestivalActRow v-else :act="act" :acts="acts" :can-manage="manager" :busy="busyIds.has(act.id)" @want="toggleWant(act)" @edit="editingActId = act.id; adding = false" @remove="removeAct(act)" />
          </template>
        </ul>
        <ActForm v-if="adding" id-prefix="add-act" :day="day ?? festival.startDate" :stages="stages" :save="saveNewAct" @cancel="adding = false" />
        <BaseButton v-else-if="!full" variant="secondary" class="add" data-testid="add-act" @click="adding = true; editingActId = null">{{ t('festivals.acts.addAct') }}</BaseButton>
        <p v-else class="tp-hint">{{ t('festivals.acts.full', { max: maxActs }) }}</p>
      </template>
    </template>
  </div>
</template>

<style scoped>
.back { justify-self: start; padding-left: 0; }
.head { display: grid; gap: var(--space-1); min-width: 0; }
.head__title { margin: 0; }
.head__line { margin: 0; }
.head__link { display: inline-flex; align-items: center; min-height: 44px; overflow-wrap: anywhere; }
.days { overflow-x: auto; }
.day { flex-direction: column; gap: 0; line-height: 1.2; }
.day__date { font-size: 0.8rem; font-weight: 400; }
.slot { list-style: none; }
.add { justify-self: start; }
.group { display: grid; gap: 2px; padding: var(--space-3); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-md); }
.group__time { margin: 0; font-size: 0.85rem; font-weight: 700; color: var(--text-muted); }
.group__name { margin: 0; font-weight: 700; }
.group__people { margin: 0; overflow-wrap: anywhere; }
.daygroup { display: grid; gap: var(--space-2); }
.daygroup__title { margin: 0; font-size: 1rem; }
</style>
