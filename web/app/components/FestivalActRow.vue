<script setup lang="ts">
import type { FestivalAct } from '~/utils/festivals'
import { clashNames, formatActTime, joinNames } from '~/utils/festivals'

const props = defineProps<{ act: FestivalAct, acts: readonly FestivalAct[], canManage: boolean, busy?: boolean }>()
const emit = defineEmits<{ want: [], edit: [], remove: [] }>()

const { t } = useI18n()
const locale = useDateLocale()
const confirming = ref(false)

const time = computed(() => formatActTime(props.act, locale.value))
const overlaps = computed(() => (props.act.wantedByMe ? joinNames(clashNames(props.act, props.acts)) : ''))

function confirmRemove() {
  confirming.value = false
  emit('remove')
}
</script>

<template>
  <li class="act" :class="{ 'act--wanted': act.wantedByMe }" data-testid="act" :data-act-id="act.id">
    <div class="act__top">
      <div class="act__body">
        <p class="act__time" data-testid="act-time">{{ time }}<template v-if="act.stage"> · <span data-testid="act-stage-text">{{ act.stage }}</span></template></p>
        <p class="act__name tp-wrap" data-testid="act-name-text">{{ act.name }}</p>
        <p v-if="act.notes" class="act__notes tp-wrap">{{ act.notes }}</p>
        <p class="act__count" data-testid="act-want-count">{{ t('festivals.wantCount', { n: act.wantCount }, act.wantCount) }}</p>
      </div>
      <button
        type="button"
        class="want"
        :aria-pressed="act.wantedByMe"
        :aria-label="t('festivals.wantLabel', { name: act.name })"
        :disabled="busy"
        data-testid="want-act"
        @click="emit('want')"
      >
        <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="act.wantedByMe ? 'M5 12l5 5 9-10' : 'M12 5v14M5 12h14'" /></svg>
        <span>{{ act.wantedByMe ? t('festivals.wantOn') : t('festivals.wantOff') }}</span>
      </button>
    </div>
    <div class="clash" aria-live="polite" data-testid="clash-region">
      <p v-if="overlaps" class="clash__badge" data-testid="clash-badge">
        <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 4l9 16H3zM12 10v4M12 17.5h.01" /></svg>
        <span>{{ t('festivals.overlapsWith', { names: overlaps }) }}</span>
      </p>
    </div>
    <div v-if="canManage" class="tp-row actions">
      <BaseButton variant="ghost" :aria-label="t('trips.itinerary.editLabel', { item: act.name })" data-testid="edit-act" @click="emit('edit')">{{ t('common.edit') }}</BaseButton>
      <BaseButton v-if="!confirming" variant="ghost" :aria-label="t('trips.itinerary.deleteLabel', { item: act.name })" data-testid="delete-act" @click="confirming = true">{{ t('common.delete') }}</BaseButton>
      <template v-else>
        <BaseButton variant="secondary" :aria-label="t('trips.itinerary.confirmDeleteLabel', { item: act.name })" data-testid="confirm-delete-act" @click="confirmRemove">{{ t('trips.itinerary.confirmDelete') }}</BaseButton>
        <BaseButton variant="ghost" @click="confirming = false">{{ t('common.cancel') }}</BaseButton>
      </template>
    </div>
  </li>
</template>

<style scoped>
.act { display: grid; gap: var(--space-2); padding: var(--space-3); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-md); list-style: none; min-width: 0; }
.act--wanted { border-color: var(--accent); }
.act__top { display: flex; align-items: flex-start; justify-content: space-between; gap: var(--space-3); }
.act__body { display: grid; gap: 2px; min-width: 0; }
.act__time { margin: 0; font-size: 0.85rem; font-weight: 700; color: var(--text-muted); }
.act__name { margin: 0; font-weight: 700; }
.act__notes { margin: 0; color: var(--text-muted); white-space: pre-line; }
.act__count { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.want {
  flex: none;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: var(--space-2);
  min-height: 44px;
  min-width: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--text);
  font: inherit;
  font-weight: 600;
  cursor: pointer;
}
.want[aria-pressed='true'] { background: var(--accent); border-color: var(--accent); color: var(--accent-contrast); }
.clash:empty { display: none; }
.clash__badge { margin: 0; display: inline-flex; align-items: flex-start; gap: var(--space-2); padding: var(--space-2) var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--warning); color: var(--warning); font-weight: 600; font-size: 0.9rem; overflow-wrap: anywhere; }
.clash__badge svg { flex: none; margin-top: 2px; }
.actions { gap: var(--space-1); }
</style>
