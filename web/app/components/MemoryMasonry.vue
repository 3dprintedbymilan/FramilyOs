<script setup lang="ts">
import type { Media } from '~/utils/memories'

defineProps<{ items: Media[] }>()
defineEmits<{ open: [media: Media] }>()
const { t } = useI18n()
const locale = useDateLocale()

function label(media: Media) {
  const date = formatTakenAt(media.takenAt, locale.value)
  return media.kind === 'Video'
    ? t('memories.tile.openVideo', { date, duration: formatDuration(media.durationSeconds) || '-' })
    : t('memories.tile.openPhoto', { date })
}
</script>

<template>
  <ul class="masonry" data-testid="masonry">
    <li v-for="media in items" :key="media.id" class="masonry__item" data-testid="memory-tile">
      <button type="button" class="tile" :aria-label="label(media)" @click="$emit('open', media)">
        <img
          v-if="thumbnailSource(media)"
          class="tile__image"
          :src="thumbnailSource(media)!"
          :alt="media.caption ?? ''"
          :width="media.width ?? undefined"
          :height="media.height ?? undefined"
          loading="lazy"
          decoding="async"
        >
        <span v-else class="tile__placeholder" aria-hidden="true" />
        <span v-if="media.kind === 'Video'" class="tile__badge" data-testid="video-badge">
          <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true"><path d="M8 5v14l11-7z" fill="currentColor" /></svg>
          <span v-if="media.durationSeconds !== null">{{ formatDuration(media.durationSeconds) }}</span>
        </span>
      </button>
    </li>
  </ul>
</template>

<style scoped>
.masonry {
  list-style: none;
  margin: 0;
  padding: 0;
  column-count: 2;
  column-gap: var(--space-2);
}
@media (min-width: 640px) {
  .masonry { column-count: 3; column-gap: var(--space-3); }
}
@media (min-width: 1024px) {
  .masonry { column-count: 4; }
}
.masonry__item {
  break-inside: avoid;
  margin: 0 0 var(--space-2);
}
@media (min-width: 640px) {
  .masonry__item { margin-bottom: var(--space-3); }
}
.tile {
  position: relative;
  display: block;
  width: 100%;
  min-height: 44px;
  padding: 0;
  border: 0;
  border-radius: var(--radius-sm);
  overflow: hidden;
  background: var(--surface-2);
  cursor: pointer;
}
.tile__image {
  display: block;
  width: 100%;
  height: auto;
  object-fit: contain;
}
.tile__placeholder {
  display: block;
  width: 100%;
  aspect-ratio: 16 / 9;
  background: var(--surface-2);
}
.tile__badge {
  position: absolute;
  right: var(--space-2);
  bottom: var(--space-2);
  display: inline-flex;
  align-items: center;
  gap: var(--space-1);
  min-height: 24px;
  padding: 2px var(--space-2);
  border-radius: 999px;
  background: rgb(10 6 18 / 75%);
  color: #fff;
  font-size: 0.8rem;
  font-weight: 600;
}
</style>
