<script setup lang="ts">
import type { CalendarItem } from '~/utils/calendar'

const props = defineProps<{ spaceId: string, enabled: boolean }>()

const { t, localeProperties } = useI18n()
const calendarApi = useCalendarApi(props.spaceId)
const locale = computed(() => localeProperties.value.language ?? 'en')
const today = todayKey()

const items = ref<CalendarItem[]>([])
const loading = ref(props.enabled)
const failed = ref(false)

async function load() {
  if (!props.enabled) return
  loading.value = true
  failed.value = false
  try {
    const all = await calendarApi.range(today, addDays(today, 30))
    items.value = all
      .filter((item) => item.type !== 'event' && compareKeys(item.start.slice(0, 10), today) >= 0)
      .sort((a, b) => a.start.localeCompare(b.start))
      .slice(0, 5)
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

function when(item: CalendarItem): string {
  const key = item.start.slice(0, 10)
  const days = daysBetween(today, key)
  if (days === 0) return t('calendar.strip.today')
  if (days === 1) return t('calendar.strip.tomorrow')
  return formatDateKey(key, locale.value, false)
}

onMounted(() => {
  void load()
})
</script>

<template>
  <BaseCard v-if="enabled" data-testid="birthday-strip">
    <h2>{{ t('calendar.strip.title') }}</h2>
    <LoadingState v-if="loading" />
    <p v-else-if="failed" class="muted" role="alert">
      {{ t('calendar.loadFailed') }}
      <button type="button" class="retry" @click="load">{{ t('states.retry') }}</button>
    </p>
    <p v-else-if="!items.length" class="muted" data-testid="strip-empty">{{ t('calendar.strip.empty') }}</p>
    <ul v-else class="list" data-testid="strip-list">
      <li v-for="item in items" :key="calendarItemKey(item)">
        <NuxtLink :to="calendarItemLink(item)" class="row" data-testid="strip-item">
          <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="calendarIconPaths[item.type]" /></svg>
          <span class="row__main">
            <span class="row__title">{{ item.title }}</span>
            <span class="row__meta">
              {{ t(`calendar.types.${item.type}`) }} · {{ when(item) }}<template v-if="item.type === 'birthday' && item.turning"> · {{ t('calendar.turning', { age: item.turning }) }}</template>
            </span>
          </span>
        </NuxtLink>
      </li>
    </ul>
    <NuxtLink :to="`/spaces/${spaceId}/dates`" class="tap-link" data-testid="see-all-dates">{{ t('calendar.strip.seeDates') }}</NuxtLink>
  </BaseCard>
</template>

<style scoped>
h2 { font-size: 1.05rem; }
.muted { margin: 0; color: var(--text-muted); }
.list { list-style: none; margin: 0 0 var(--space-2); padding: 0; display: grid; gap: var(--space-2); }
.row { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; padding: var(--space-2) var(--space-3); border-radius: var(--radius-md); background: var(--surface-2); color: var(--text); text-decoration: none; }
.row svg { flex: none; color: var(--accent); }
.row__main { display: grid; min-width: 0; }
.row__title { font-weight: 700; overflow-wrap: anywhere; }
.row__meta { color: var(--text-muted); font-size: 0.9rem; }
.retry { min-height: 44px; padding: 0 var(--space-3); background: none; border: 0; color: var(--accent); font: inherit; text-decoration: underline; cursor: pointer; }
</style>
