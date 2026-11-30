<script setup lang="ts">
import type { DayMove, EventItem } from '~/utils/events'

const props = defineProps<{ spaceId: string }>()

const { t, localeProperties } = useI18n()
const eventsApi = useEventsApi(props.spaceId)
const locale = computed(() => localeProperties.value.language ?? 'en')

const today = todayKey()
const initial = monthOfKey(today)
const year = ref(initial.year)
const month = ref(initial.month)
const activeKey = ref(today)

const events = ref<EventItem[]>([])
const loading = ref(true)
const failed = ref(false)
let ticket = 0

const weeks = computed(() => buildMonthGrid(year.value, month.value, today))
const byDay = computed(() => groupEventsByDay(events.value))
const heading = computed(() => formatMonthLabel(year.value, month.value, locale.value))
const weekdays = computed(() => weekdayLabels(locale.value))
const dayEvents = computed(() => byDay.value.get(activeKey.value) ?? [])
const grid = ref<HTMLElement | null>(null)

async function load() {
  const mine = ++ticket
  loading.value = true
  failed.value = false
  try {
    const { from, to } = gridRange(weeks.value)
    const collected: EventItem[] = []
    let cursor: string | null = null
    for (let guard = 0; guard < 10; guard++) {
      const page = await eventsApi.list({ from, to, cursor, limit: 50 })
      collected.push(...page.items)
      cursor = page.nextCursor
      if (!cursor) break
    }
    if (mine !== ticket) return
    events.value = mergePage([], collected, (item) => item.id)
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
  return t('events.month.dayLabel', { date: formatDayHeading(day.key, locale.value) }, count)
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="month">
    <div class="month__bar">
      <button type="button" class="nav" :aria-label="t('events.month.previous')" data-testid="month-prev" @click="shift(-1)">
        <span aria-hidden="true">&lsaquo;</span>
      </button>
      <h3 id="month-heading" class="month__heading" aria-live="polite" data-testid="month-heading">{{ heading }}</h3>
      <button type="button" class="nav" :aria-label="t('events.month.next')" data-testid="month-next" @click="shift(1)">
        <span aria-hidden="true">&rsaquo;</span>
      </button>
      <BaseButton variant="secondary" class="month__today" data-testid="month-today" @click="goToday">{{ t('events.month.today') }}</BaseButton>
    </div>

    <BaseCard v-if="failed"><ErrorState :message="t('events.month.loadFailed')" @retry="load" /></BaseCard>

    <div
      ref="grid"
      class="grid"
      role="grid"
      aria-labelledby="month-heading"
      :aria-busy="loading"
      data-testid="month-grid"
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
            <span v-if="byDay.get(day.key)?.length" class="day__events" aria-hidden="true">
              <span v-for="event in byDay.get(day.key)!.slice(0, 2)" :key="event.id" class="chip" data-testid="day-chip">
                <span class="chip__dot" />
                <span class="chip__text">{{ event.title }}</span>
              </span>
              <span v-if="byDay.get(day.key)!.length > 2" class="chip chip--more">{{ t('events.month.more', { n: byDay.get(day.key)!.length - 2 }) }}</span>
            </span>
          </button>
        </div>
      </div>
    </div>

    <section class="day-list" aria-live="polite" data-testid="day-events">
      <h3>{{ formatDayHeading(activeKey, locale) }}</h3>
      <LoadingState v-if="loading && !events.length" />
      <p v-else-if="!dayEvents.length" class="muted">{{ t('events.month.noEvents') }}</p>
      <ul v-else class="cards">
        <li v-for="event in dayEvents" :key="event.id"><EventCard :event="event" /></li>
      </ul>
    </section>
  </div>
</template>

<style scoped>
.month { display: grid; gap: var(--space-4); }
.month__bar { display: flex; align-items: center; gap: var(--space-2); }
.month__heading { flex: 1; margin: 0; text-align: center; }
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
.month__today { flex: none; }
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
.day__events { display: flex; flex-wrap: wrap; justify-content: center; gap: 2px; max-width: 100%; }
.chip { display: inline-flex; align-items: center; gap: 3px; min-width: 0; font-size: 0.7rem; }
.chip__dot { width: 7px; height: 7px; border-radius: 50%; background: var(--accent); flex: none; }
.chip__text { display: none; }
.chip--more { color: var(--text-muted); }
@media (min-width: 640px) {
  .day { min-height: 92px; align-items: stretch; padding: var(--space-1) var(--space-2); }
  .day__num { align-self: flex-start; }
  .day__events { flex-direction: column; flex-wrap: nowrap; justify-content: flex-start; gap: 2px; }
  .chip { padding: 1px 6px; border-radius: 6px; background: var(--surface-2); border: 1px solid var(--border); }
  .chip__dot { display: none; }
  .chip__text { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; text-align: left; }
  .chip--more { background: transparent; border-color: transparent; }
}
@media (hover: hover) {
  .day:hover { background: var(--surface-2); }
}
.day-list { display: grid; gap: var(--space-3); }
.day-list h3 { margin: 0; }
.muted { margin: 0; color: var(--text-muted); }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
</style>
