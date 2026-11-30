<script setup lang="ts">
import type { Reaction } from '~/utils/feed'

defineProps<{ reactions: Reaction[], disabled?: boolean }>()
defineEmits<{ toggle: [emoji: string] }>()
const { t } = useI18n()
</script>

<template>
  <div class="bar" role="group" :aria-label="t('feed.reactions.label')">
    <button
      v-for="emoji in reactionEmojis"
      :key="emoji"
      type="button"
      class="reaction"
      :class="{ 'is-mine': reactionFor(reactions, emoji).reactedByMe }"
      :aria-pressed="reactionFor(reactions, emoji).reactedByMe"
      :aria-label="reactionFor(reactions, emoji).count ? t('feed.reactions.reactCount', { emoji, n: reactionFor(reactions, emoji).count }) : t('feed.reactions.react', { emoji })"
      :disabled="disabled"
      @click="$emit('toggle', emoji)"
    >
      <span aria-hidden="true">{{ emoji }}</span>
      <span v-if="reactionFor(reactions, emoji).count" class="reaction__count" aria-hidden="true">{{ reactionFor(reactions, emoji).count }}</span>
    </button>
  </div>
</template>

<style scoped>
.bar { display: flex; flex-wrap: wrap; gap: var(--space-1); }
.reaction {
  display: inline-flex;
  align-items: center;
  gap: var(--space-1);
  min-height: 36px;
  min-width: 44px;
  justify-content: center;
  padding: 0 var(--space-2);
  border-radius: 999px;
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  cursor: pointer;
}
.reaction.is-mine { border-color: var(--accent); background: color-mix(in srgb, var(--accent) 18%, var(--surface)); font-weight: 700; }
.reaction__count { font-size: 0.85rem; }
@media (pointer: coarse) {
  .reaction { min-height: 44px; }
}
</style>
