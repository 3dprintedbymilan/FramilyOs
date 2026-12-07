<script setup lang="ts">
import { progressPercent } from '~/utils/lists'

const props = defineProps<{ done: number, total: number, wishlist?: boolean }>()
const { t } = useI18n()
const percent = computed(() => progressPercent(props.done, props.total))
const text = computed(() => {
  if (props.total === 0) return t('lists.progress.empty')
  return props.wishlist ? t('lists.progress.received', { done: props.done, total: props.total }) : t('lists.progress.done', { done: props.done, total: props.total })
})
</script>

<template>
  <div class="progress" data-testid="list-progress">
    <div class="progress__track" role="progressbar" :aria-valuemin="0" :aria-valuemax="Math.max(total, 1)" :aria-valuenow="done" :aria-valuetext="text" :aria-label="t('lists.progress.label')">
      <div class="progress__fill" :style="{ width: `${percent}%` }" />
    </div>
    <p class="progress__text" data-testid="list-progress-text">{{ text }}</p>
  </div>
</template>

<style scoped>
.progress { display: grid; gap: var(--space-1); }
.progress__track { height: 8px; border-radius: 999px; background: var(--surface-2); border: 1px solid var(--border); overflow: hidden; }
.progress__fill { height: 100%; background: var(--accent); }
.progress__text { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
</style>
