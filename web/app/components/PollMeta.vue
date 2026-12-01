<script setup lang="ts">
import type { Poll } from '~/utils/polls'

const props = defineProps<{ poll: Poll }>()

const { t, locale, who } = useAuthorText()
const closing = computed(() => closingInfo(props.poll))
const closingText = computed(() => {
  const info = closing.value
  if (info.kind === 'none') return props.poll.isClosed ? t('polls.closedPlain') : ''
  const when = formatMoment(info.at, locale.value)
  return info.kind === 'closesAt' ? t('polls.closesAt', { when }) : t('polls.closedOn', { when })
})
</script>

<template>
  <p class="meta">
    <StatusBadge :tone="poll.isClosed ? 'neutral' : 'success'" data-testid="poll-status">{{ poll.isClosed ? t('polls.statusClosed') : t('polls.statusOpen') }}</StatusBadge>
    <span data-testid="poll-voters">{{ t('polls.voters', poll.totalVoters) }}</span>
    <span v-if="closingText" data-testid="poll-closing">{{ closingText }}</span>
    <span>{{ t('polls.startedBy', { name: who(poll.createdBy) }) }}</span>
    <span v-if="poll.anonymous" data-testid="poll-anonymous">{{ t('polls.anonymousBadge') }}</span>
  </p>
</template>

<style scoped>
.meta { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-1) var(--space-3); margin: 0; color: var(--text-muted); font-size: 0.875rem; }
</style>
