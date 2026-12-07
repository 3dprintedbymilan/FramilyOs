<script setup lang="ts">
import type { DayMove } from '~/utils/events'
import type { CalendarItem, CalendarItemType } from '~/utils/calendar'
import type { SpaceSummary } from '~/utils/spaces'

const props = defineProps<{ spaceId?: string }>()

const { t, localeProperties } = useI18n()
const api = useApi()
const calendarApi = useCalendarApi(props.spaceId)
const locale = computed(() => localeProperties.value.language ?? 'en')

const today = todayKey()
const initial = monthOfKey(today)
const year = ref(initial.year)
const month = ref(initial.month)
const activeKey = ref(today)
const view = ref<'month' | 'agenda'>('month')

const items = ref<CalendarItem[]>([])
const loading = ref(true)
const failed = ref(false)
const spaces = ref<SpaceSummary[]>([])
const filters = reactive(defaultFilters())
let ticket = 0

const weeks = computed(() => buildMonthGrid(year.value, month.value, today))
const heading = computed(() => formatMonthLabel(year.value, month.value, locale.value))
const weekdays = computed(() => weekdayLabels(locale.value))
const visible = computed(() => applyFilters(items.value, filters))
const byDay = computed(() => groupItemsByDay(visible.value))
const dayItems = computed(() => byDay.value.get(activeKey.value) ?? [])
const monthKeys = computed(() => sortedDayKeys(byDay.value).filter((key) => {
  const parsed = monthOfKey(key)
  return parsed.year === year.value && parsed.month === month.value
}))
const monthCount = computed(() => new Set(monthKeys.value.flatMap((key) => (byDay.value.get(key) ?? []).map(calendarItemKey))).size)
const filtered = computed(() => hasActiveCalendarFilters(filters))
const grid = ref<HTMLElement | null>(null)
const status = computed(() => (loading.value ? '' : failed.value ? '' : t('calendar.monthSummary', { n: monthCount.value }, monthCount.value)))

const typeToggles = computed<{ type: CalendarItemType, label: string }[]>(() => [
  { type: 'event', label: 'calendar.filters.events' },
  { type: 'birthday', label: 'calendar.filters.birthdays' },
  { type: 'important_date', label: 'calendar.filters.dates' },
  { type: 'list_item', label: 'calendar.filters.lists' },
  { type: 'trip', label: 'calendar.filters.trips' },
  { type: 'trip_item', label: 'calendar.filters.tripItems' },
  { type: 'festival', label: 'calendar.filters.festivals' },
  ...(props.spaceId ? [] : [{ type: 'external' as const, label: 'calendar.filters.mine' }]),
])

async function load() {
  const mine = ++ticket
  loading.value = true
  failed.value = false
  try {
    const first = weeks.value[0]![0]!.key
    const last = weeks.value[weeks.value.length - 1]![6]!.key
    const { from, to } = calendarRangeKeys(first, last)
    const result = await calendarApi.range(from, to)
    if (mine !== ticket) return
    items.value = result
  }
  catch {
    if (mine !== ticket) return
    failed.value = true
  }
  finally {
    if (mine === ticket) loading.value = false
  }
}

function goTo(key: string) {
  const target = monthOfKey(key)
  const changed = target.year !== year.value || target.month !== month.value
  activeKey.value = key
  if (changed) {
    year.value = target.year
    month.value = target.month
    void load()
  }
}

function shift(delta: number) {
  const next = shiftMonth(year.value, month.value, delta)
  year.value = next.year
  month.value = next.month
  const current = monthOfKey(today)
  activeKey.value = next.year === current.year && next.month === current.month
    ? today
    : `${String(next.year).padStart(4, '0')}-${String(next.month + 1).padStart(2, '0')}-01`
  void load()
}

function goToday() {
  goTo(today)
  focusDay(today)
}

function focusDay(key: string) {
  void nextTick(() => {
    grid.value?.querySelector<HTMLButtonElement>(`[data-day="${key}"]`)?.focus()
  })
}

const moves: Record<string, DayMove> = {
  ArrowLeft: 'left',
  ArrowRight: 'right',
  ArrowUp: 'up',
  ArrowDown: 'down',
  Home: 'home',
  End: 'end',
  PageUp: 'pageUp',
  PageDown: 'pageDown',
}

function onKey(event: KeyboardEvent) {
  const move = moves[event.key]
  if (!move || event.altKey || event.ctrlKey || event.metaKey) return
  event.preventDefault()
  const key = moveDay(activeKey.value, move)
  goTo(key)
  focusDay(key)
}

function dayLabel(day: { key: string }): string {
  const count = byDay.value.get(day.key)?.length ?? 0
  return t('calendar.dayLabel', { date: formatDayHeading(day.key, locale.value) }, count)
}

function toggleType(type: CalendarItemType) {
  filters.types[type] = !filters.types[type]
}

function clearFilters() {
  Object.assign(filters, defaultFilters())
}

onMounted(async () => {
  void load()
  if (!props.spaceId) {
    try {
      spaces.value = await api.get<SpaceSummary[]>('/api/spaces')
    }
    catch {
      spaces.value = []
    }
  }
})
</script>

<template>
  <div class="calendar">
    <div class="bar">
      <button type="button" class="nav" :aria-label="t('calendar.previous')" data-testid="calendar-prev" @click="shift(-1)">
        <span aria-hidden="true">&lsaquo;</span>
      </button>
      <h2 id="calendar-heading" class="bar__heading" aria-live="polite" data-testid="calendar-heading">{{ heading }}</h2>
      <button type="button" class="nav" :aria-label="t('calendar.next')" data-testid="calendar-next" @click="shift(1)">
        <span aria-hidden="true">&rsaquo;</span>
      </button>
      <BaseButton variant="secondary" class="bar__today" data-testid="calendar-today" @click="goToday">{{ t('calendar.today') }}</BaseButton>
    </div>

    <BaseCard>
      <div class="filters" role="group" :aria-label="t('calendar.filters.label')">
        <button
          v-for="toggle in typeToggles"
          :key="toggle.type"
          type="button"
          class="toggle"
          :aria-pressed="filters.types[toggle.type]"
          :data-testid="`filter-${toggle.type}`"
          :title="toggle.type === 'external' ? t('calendar.filters.mineHint') : undefined"
          @click="toggleType(toggle.type)"
        >
          <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="calendarIconPaths[toggle.type]" /></svg>
          <span>{{ t(toggle.label) }}</span>
          <span class="toggle__state" aria-hidden="true">{{ filters.types[toggle.type] ? '✓' : '' }}</span>
        </button>
        <div v-if="!spaceId && spaces.length > 1" class="field">
          <label for="calendar-space" class="visually-hidden">{{ t('calendar.filters.space') }}</label>
          <select id="calendar-space" v-model="filters.spaceId" class="field__input" data-testid="filter-space">
            <option value="">{{ t('calendar.filters.allSpaces') }}</option>
            <option v-for="space in spaces" :key="space.id" :value="space.id">{{ space.name }}</option>
          </select>
        </div>
        <div class="views" role="group" :aria-label="t('calendar.view.label')">
          <button type="button" class="toggle" :aria-pressed="view === 'month'" data-testid="view-month" @click="view = 'month'">{{ t('calendar.view.month') }}</button>
          <button type="button" class="toggle" :aria-pressed="view === 'agenda'" data-testid="view-agenda" @click="view = 'agenda'">{{ t('calendar.view.agenda') }}</button>
        </div>
      </div>
    </BaseCard>

    <p class="summary" role="status" data-testid="calendar-summary">{{ status }}</p>

    <BaseCard v-if="failed" data-testid="calendar-error"><ErrorState :message="t('calendar.loadFailed')" @retry="load" /></BaseCard>

    <template v-else-if="view === 'month'">
      <div
        ref="grid"
        class="grid"
        role="grid"
        aria-labelledby="calendar-heading"
        :aria-busy="loading"
        data-testid="calendar-grid"
        @keydown="onKey"
      >
        <div role="row" class="row row--head">
          <div v-for="weekday in weekdays" :key="weekday.long" role="columnheader" class="head" :aria-label="weekday.long">{{ weekday.short }}</div>
        </div>
        <div v-for="week in weeks" :key="week[0]!.key" role="row" class="row">
          <div
            v-for="day in week"
            :key="day.key"
            role="gridcell"
            class="cell"
            :aria-selected="day.key === activeKey"
            :aria-current="day.isToday ? 'date' : undefined"
          >
            <button
              type="button"
              class="day"
              :class="{ 'day--out': !day.inMonth, 'day--today': day.isToday, 'day--active': day.key === activeKey }"
              :data-day="day.key"
              :data-count="byDay.get(day.key)?.length ?? 0"
              :tabindex="day.key === activeKey ? 0 : -1"
              :aria-label="dayLabel(day)"
              @click="goTo(day.key)"
              @focus="activeKey = day.key"
            >
              <span class="day__num" aria-hidden="true">{{ day.day }}</span>
              <span v-if="byDay.get(day.key)?.length" class="day__items" aria-hidden="true">
                <span v-for="item in byDay.get(day.key)!.slice(0, 2)" :key="calendarItemKey(item)" class="chip" :data-type="item.type" data-testid="day-chip">
                  <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path :d="calendarIconPaths[item.type]" /></svg>
                  <span class="chip__text">{{ item.title }}</span>
                </span>
                <span v-if="byDay.get(day.key)!.length > 2" class="chip chip--more">{{ t('events.month.more', { n: byDay.get(day.key)!.length - 2 }) }}</span>
              </span>
            </button>
          </div>
        </div>
      </div>

      <section class="day-list" aria-live="polite" data-testid="calendar-day">
        <h3>{{ formatDayHeading(activeKey, locale) }}</h3>
        <LoadingState v-if="loading && !items.length" />
        <p v-else-if="!dayItems.length" class="muted">{{ filtered && items.length ? t('calendar.noItemsFiltered') : t('calendar.noItems') }}</p>
        <ul v-else class="cards">
          <li v-for="item in dayItems" :key="calendarItemKey(item)"><CalendarItemRow :item="item" :show-space="!spaceId" /></li>
        </ul>
        <BaseButton v-if="filtered" variant="secondary" class="clear" data-testid="clear-filters" @click="clearFilters">{{ t('calendar.filters.clear') }}</BaseButton>
      </section>
    </template>

    <section v-else class="agenda" aria-live="polite" data-testid="calendar-agenda">
      <LoadingState v-if="loading && !items.length" />
      <BaseCard v-else-if="!monthKeys.length" data-testid="agenda-empty">
        <EmptyState :title="t('calendar.emptyTitle')" :hint="filtered && items.length ? t('calendar.noItemsFiltered') : t('calendar.emptyHint')">
          <BaseButton v-if="filtered" variant="secondary" @click="clearFilters">{{ t('calendar.filters.clear') }}</BaseButton>
        </EmptyState>
      </BaseCard>
      <template v-else>
        <div v-for="key in monthKeys" :key="key" class="agenda__day" data-testid="agenda-day">
          <h3>{{ formatDayHeading(key, locale) }}</h3>
          <ul class="cards">
            <li v-for="item in byDay.get(key)" :key="calendarItemKey(item)"><CalendarItemRow :item="item" :show-space="!spaceId" /></li>
          </ul>
        </div>
      </template>
    </section>
  </div>
</template>

<style scoped>
.calendar { display: grid; gap: var(--space-4); }
.bar { display: flex; align-items: center; gap: var(--space-2); }
.bar__heading { flex: 1; margin: 0; text-align: center; font-size: 1.2rem; }
.nav {
  width: 44px;
  height: 44px;
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--text);
  font-size: 1.5rem;
  line-height: 1;
  cursor: pointer;
}
.bar__today { flex: none; }
.filters { display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; }
.toggle {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  cursor: pointer;
}
.toggle[aria-pressed='true'] { background: var(--accent); color: var(--accent-contrast); border-color: var(--accent); font-weight: 700; }
.toggle__state { min-width: 1ch; }
.views { display: flex; gap: var(--space-2); margin-left: auto; }
.field { min-width: 0; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; max-width: 100%; }
.summary { margin: 0; color: var(--text-muted); font-size: 0.9rem; min-height: 1.2em; }
.grid { border: 1px solid var(--border); border-radius: var(--radius-lg); background: var(--surface); overflow: hidden; }
.row { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); }
.row + .row { border-top: 1px solid var(--border); }
.head { padding: var(--space-2) 0; text-align: center; font-size: 0.75rem; font-weight: 700; color: var(--text-muted); text-transform: uppercase; }
.cell { min-width: 0; border-left: 1px solid var(--border); }
.cell:first-child { border-left: 0; }
.day {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: 2px;
  width: 100%;
  min-height: 56px;
  padding: var(--space-1) 2px;
  border: 2px solid transparent;
  background: transparent;
  color: var(--text);
  font: inherit;
  cursor: pointer;
}
.day--out { color: var(--text-muted); opacity: 0.7; }
.day__num { display: inline-grid; place-items: center; min-width: 26px; height: 26px; border-radius: 50%; font-size: 0.9rem; }
.day--today .day__num { background: var(--accent); color: var(--accent-contrast); font-weight: 700; }
.day--active { border-color: var(--accent); background: var(--surface-2); }
.day__items { display: flex; flex-wrap: wrap; justify-content: center; gap: 2px; max-width: 100%; }
.chip { display: inline-flex; align-items: center; gap: 3px; min-width: 0; font-size: 0.7rem; color: var(--accent); }
.chip__text { display: none; }
.chip--more { color: var(--text-muted); }
@media (min-width: 640px) {
  .day { min-height: 92px; align-items: stretch; padding: var(--space-1) var(--space-2); }
  .day__num { align-self: flex-start; }
  .day__items { flex-direction: column; flex-wrap: nowrap; justify-content: flex-start; gap: 2px; }
  .chip { padding: 1px 6px; border-radius: 6px; background: var(--surface-2); border: 1px solid var(--border); color: var(--text); }
  .chip svg { color: var(--accent); flex: none; }
  .chip__text { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; text-align: left; }
  .chip--more { background: transparent; border-color: transparent; }
}
@media (hover: hover) {
  .day:hover { background: var(--surface-2); }
}
.day-list, .agenda { display: grid; gap: var(--space-3); }
.day-list h3, .agenda h3 { margin: 0; font-size: 1.05rem; }
.agenda__day { display: grid; gap: var(--space-2); }
.muted { margin: 0; color: var(--text-muted); }
.clear { justify-self: start; }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
</style>
