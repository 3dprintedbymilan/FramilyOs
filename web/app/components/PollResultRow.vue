<script setup lang="ts">
import type { ResultRow } from '~/utils/polls'

const props = defineProps<{ row: ResultRow, label: string, tied?: boolean, rowId: string }>()
defineSlots<{ control?(props: { inputId: string, describedBy: string }): unknown }>()

const { t } = useI18n()
const locale = useDateLocale()
const figures = computed(() => t('polls.figures', { votes: t('polls.votes', props.row.option.voteCount), percent: formatShare(props.row.percent, locale.value) }))
const inputId = computed(() => `${props.rowId}-input`)
const describedBy = computed(() => `${props.rowId}-figures`)
</script>

<template>
  <div class="result" :class="{ 'result--winner': row.winner, 'result--mine': row.mine }" :data-testid="`option-${row.option.id}`" :data-percent="row.percent" :data-votes="row.option.voteCount">
    <div class="result__head">
      <slot name="control" :input-id="inputId" :described-by="describedBy">
        <span class="result__label" data-testid="option-label">{{ label }}</span>
      </slot>
      <span :id="describedBy" class="result__figures" data-testid="option-figures">{{ figures }}</span>
    </div>
    <span class="bar" aria-hidden="true"><span class="bar__fill" :style="{ width: `${row.percent}%` }" /></span>
    <p v-if="row.mine || row.winner" class="result__marks">
      <span v-if="row.mine" class="mark" data-testid="my-choice"><svg viewBox="0 0 24 24" width="14" height="14" aria-hidden="true"><path d="M5 12l5 5 9-10" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round" /></svg>{{ t('polls.yourChoice') }}</span>
      <span v-if="row.winner" class="mark mark--winner" data-testid="winner-badge">{{ tied ? t('polls.tiedWinner') : t('polls.winner') }}</span>
    </p>
  </div>
</template>

<style scoped>
.result { display: grid; gap: var(--space-1); min-width: 0; }
.result__head { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); min-width: 0; }
.result__label { min-width: 0; overflow-wrap: anywhere; font-weight: 600; }
.result__figures { flex: none; color: var(--text-muted); font-size: 0.875rem; font-variant-numeric: tabular-nums; text-align: right; }
.bar { display: block; height: 10px; border-radius: 999px; background: var(--surface-2); border: 1px solid var(--border); overflow: hidden; }
.bar__fill { display: block; height: 100%; background: var(--accent); border-radius: 999px; }
.result--winner .bar { border-color: var(--success); }
.result--winner .bar__fill { background: var(--success); }
.result__marks { display: flex; flex-wrap: wrap; gap: var(--space-2); margin: 0; }
.mark { display: inline-flex; align-items: center; gap: var(--space-1); font-size: 0.8rem; font-weight: 700; color: var(--accent); }
.mark--winner { color: var(--success); }
</style>
