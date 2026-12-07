<script setup lang="ts">
import type { CalendarItem } from '~/utils/calendar'
import { calendarIconPaths, calendarItemLink, dateSpanKeys, externalWhen } from '~/utils/calendar'
import { formatDateRange } from '~/utils/trips'

const props = defineProps<{ item: CalendarItem, showSpace?: boolean }>()

const { t, localeProperties } = useI18n()
const locale = computed(() => localeProperties.value.language ?? 'en')
const external = computed(() => props.item.type === 'external')
const NuxtLinkComponent = resolveComponent('NuxtLink')

const detail = computed(() => {
  const item = props.item
  if (item.type === 'external') return formatEventWhen(externalWhen(item), locale.value).text
  if (item.type === 'event') {
    return formatEventWhen({ startsAt: item.start, endsAt: item.end, timeZone: item.timeZone ?? localTimeZone(), allDay: item.allDay }, locale.value).text
  }
  if (item.type === 'trip' || item.type === 'festival') {
    const last = dateSpanKeys(item.start, item.end).at(-1) ?? item.start.slice(0, 10)
    return formatDateRange(item.start.slice(0, 10), last, locale.value)
  }
  if (item.type === 'trip_item') return formatEventWhen({ startsAt: item.start, endsAt: item.end, timeZone: localTimeZone(), allDay: item.allDay }, locale.value).text
  if (item.type === 'birthday') return item.turning ? t('calendar.turning', { age: item.turning }) : ''
  return item.kind ? t(`calendar.kinds.${item.kind}`) : ''
})
</script>

<template>
  <component
    :is="external ? 'div' : NuxtLinkComponent"
    v-bind="external ? {} : { to: calendarItemLink(item) }"
    class="row"
    :class="{ 'row--external': external }"
    :data-type="item.type"
    data-testid="calendar-item"
  >
    <svg class="row__icon" viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="calendarIconPaths[item.type]" /></svg>
    <span class="row__main">
      <span class="row__kind">
        {{ external ? t('calendar.external.private') : t(`calendar.types.${item.type}`) }}
      </span>
      <span class="row__title" data-testid="calendar-item-title">{{ item.title }}</span>
      <span v-if="detail" class="row__meta">{{ detail }}</span>
      <span v-if="external && item.location" class="row__meta">{{ item.location }}</span>
      <span v-if="external && item.calendarName" class="row__meta" data-testid="external-calendar">{{ t('calendar.external.from', { calendar: item.calendarName }) }}</span>
      <span v-if="external" class="row__meta">{{ t('calendar.external.onlyYou') }}</span>
      <span v-if="showSpace && item.spaceName" class="row__meta">{{ t('events.homeIn', { space: item.spaceName }) }}</span>
      <span v-if="item.myRsvp" class="row__meta"><StatusBadge :tone="rsvpTone(item.myRsvp)">{{ t(`events.status.${item.myRsvp}`) }}</StatusBadge></span>
    </span>
  </component>
</template>

<style scoped>
.row {
  display: flex;
  align-items: flex-start;
  gap: var(--space-3);
  min-height: 44px;
  padding: var(--space-3);
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  color: var(--text);
  text-decoration: none;
}
.row--external { background: var(--surface-2); border-style: dashed; }
.row--external .row__title { font-weight: 600; }
.row__icon { flex: none; margin-top: 2px; color: var(--accent); }
.row--external .row__icon { color: var(--text-muted); }
.row__main { display: grid; gap: 2px; min-width: 0; }
.row__kind { font-size: 0.75rem; font-weight: 700; text-transform: uppercase; letter-spacing: 0.04em; color: var(--text-muted); }
.row__title { font-weight: 700; overflow-wrap: anywhere; }
.row__meta { color: var(--text-muted); font-size: 0.9rem; overflow-wrap: anywhere; }
@media (hover: hover) {
  a.row:hover { border-color: var(--accent); }
}
</style>
