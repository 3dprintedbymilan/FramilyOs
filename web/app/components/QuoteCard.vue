<script setup lang="ts">
import type { Quote } from '~/utils/quotes'

const props = withDefaults(defineProps<{ quote: Quote, compact?: boolean }>(), { compact: false })
defineEmits<{ favorite: [quote: Quote], edit: [quote: Quote], remove: [quote: Quote] }>()

const { t, locale } = useAuthorText()
const speaker = computed(() => attributionOf(props.quote, t('people.formerMember')))
const when = computed(() => (props.quote.saidOn ? dayLabel(props.quote.saidOn, locale.value) : ''))
</script>

<template>
  <figure class="quote" :data-testid="compact ? 'random-quote' : 'quote-card'" :data-quote-id="quote.id">
    <blockquote class="quote__text" data-testid="quote-text">{{ quote.text }}</blockquote>
    <figcaption class="quote__caption">
      <span v-if="speaker" class="quote__who" data-testid="quote-speaker">{{ speaker }}</span>
      <span v-else class="quote__who quote__who--unknown" data-testid="quote-speaker">{{ t('quotes.unknownSpeaker') }}</span>
      <span v-if="when" data-testid="quote-date">{{ when }}</span>
    </figcaption>
    <p v-if="quote.context" class="quote__context" data-testid="quote-context">{{ quote.context }}</p>
    <div v-if="!compact" class="quote__actions">
      <button
        type="button"
        class="star"
        :aria-pressed="quote.favoritedByMe"
        :aria-label="t('quotes.favoriteLabel')"
        data-testid="favorite"
        @click="$emit('favorite', quote)"
      >
        <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true"><path d="M12 3l2.6 5.6 6.1.7-4.5 4.2 1.2 6L12 16.5 6.6 19.5l1.2-6L3.3 9.3l6.1-.7z" :fill="quote.favoritedByMe ? 'currentColor' : 'none'" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round" /></svg>
        <span data-testid="favorite-count">{{ quote.favoriteCount }}</span>
      </button>
      <template v-if="quote.canManage">
        <button type="button" class="action" data-testid="edit-quote" @click="$emit('edit', quote)">{{ t('quotes.edit') }}</button>
        <button type="button" class="action" data-testid="delete-quote" @click="$emit('remove', quote)">{{ t('quotes.delete') }}</button>
      </template>
    </div>
  </figure>
</template>

<style scoped>
.quote { margin: 0; display: grid; gap: var(--space-2); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-left: 4px solid var(--accent); border-radius: var(--radius-lg); box-shadow: var(--shadow); min-width: 0; }
.quote__text { margin: 0; font-size: 1.1rem; overflow-wrap: anywhere; white-space: pre-line; }
.quote__caption { display: flex; flex-wrap: wrap; gap: var(--space-1) var(--space-3); color: var(--text-muted); font-size: 0.9rem; }
.quote__who { font-weight: 700; color: var(--text); }
.quote__who--unknown { font-weight: 400; color: var(--text-muted); }
.quote__context { margin: 0; color: var(--text-muted); font-size: 0.9rem; overflow-wrap: anywhere; }
.quote__actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); }
.star, .action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: var(--space-2);
  min-height: 44px;
  min-width: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  cursor: pointer;
}
.star[aria-pressed='true'] { color: var(--accent); border-color: var(--accent); font-weight: 700; }
</style>
