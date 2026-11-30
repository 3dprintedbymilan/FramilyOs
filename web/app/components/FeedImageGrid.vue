<script setup lang="ts">
import type { ImageRef } from '~/utils/feed'

const props = defineProps<{ images: ImageRef[], authorName: string }>()
defineEmits<{ open: [index: number] }>()
const { t } = useI18n()
const count = computed(() => Math.min(props.images.length, 4))
</script>

<template>
  <ul v-if="images.length" class="grid" :class="`grid--${count}`" data-testid="image-grid">
    <li v-for="(image, index) in images.slice(0, 4)" :key="image.key">
      <button type="button" class="cell" :aria-label="t('feed.post.openImage', { n: index + 1, total: images.length })" @click="$emit('open', index)">
        <img :src="image.url" :alt="t('feed.post.imageAlt', { n: index + 1, total: images.length, name: authorName })" loading="lazy">
      </button>
    </li>
  </ul>
</template>

<style scoped>
.grid {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  gap: var(--space-1);
  border-radius: var(--radius-md);
  overflow: hidden;
}
.grid--1 { grid-template-columns: 1fr; }
.grid--2, .grid--4 { grid-template-columns: 1fr 1fr; }
.grid--3 { grid-template-columns: 1fr 1fr; }
.grid--3 li:first-child { grid-column: 1 / -1; }
.cell {
  display: block;
  width: 100%;
  height: 100%;
  padding: 0;
  border: 0;
  background: var(--surface-2);
  cursor: zoom-in;
}
.cell img { display: block; width: 100%; object-fit: cover; aspect-ratio: 4 / 3; }
.grid--1 .cell img { aspect-ratio: auto; max-height: 480px; object-fit: contain; }
.grid--3 li:first-child img { aspect-ratio: 16 / 9; }
</style>
