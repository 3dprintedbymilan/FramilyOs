<script setup lang="ts">
import type { ImageRef } from '~/utils/feed'

const props = defineProps<{ images: ImageRef[], alt: string }>()
const index = defineModel<number | null>({ default: null })
const { t } = useI18n()
const dialog = ref<HTMLDialogElement | null>(null)

const image = computed(() => (index.value === null ? null : props.images[index.value] ?? null))

watch(index, (value) => {
  const element = dialog.value
  if (!element) return
  if (value !== null && !element.open) element.showModal()
  if (value === null && element.open) element.close()
})

function step(delta: number) {
  if (index.value === null) return
  index.value = (index.value + delta + props.images.length) % props.images.length
}

function onKeydown(event: KeyboardEvent) {
  if (props.images.length < 2) return
  if (event.key === 'ArrowRight') {
    event.preventDefault()
    step(1)
  }
  else if (event.key === 'ArrowLeft') {
    event.preventDefault()
    step(-1)
  }
}

function onBackdropClick(event: MouseEvent) {
  if (event.target === dialog.value) index.value = null
}
</script>

<template>
  <dialog ref="dialog" class="lightbox" :aria-label="t('feed.lightbox.label')" data-testid="lightbox" @close="index = null" @keydown="onKeydown" @click="onBackdropClick">
    <div v-if="image" class="lightbox__body">
      <img :src="image.url" :alt="alt">
      <p v-if="images.length > 1" class="lightbox__position" aria-live="polite">
        {{ t('feed.lightbox.position', { n: (index ?? 0) + 1, total: images.length }) }}
      </p>
      <div class="lightbox__controls">
        <BaseButton v-if="images.length > 1" variant="secondary" @click="step(-1)">{{ t('feed.lightbox.previous') }}</BaseButton>
        <BaseButton v-if="images.length > 1" variant="secondary" @click="step(1)">{{ t('feed.lightbox.next') }}</BaseButton>
        <BaseButton variant="primary" autofocus @click="index = null">{{ t('feed.lightbox.close') }}</BaseButton>
      </div>
    </div>
  </dialog>
</template>

<style scoped>
.lightbox {
  max-width: min(96vw, 1100px);
  max-height: 96vh;
  padding: var(--space-3);
  background: var(--surface);
  color: var(--text);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
}
.lightbox::backdrop { background: rgb(10 6 18 / 80%); }
.lightbox__body { display: grid; gap: var(--space-3); justify-items: center; }
.lightbox img { max-width: 100%; max-height: calc(96vh - 130px); object-fit: contain; border-radius: var(--radius-sm); }
.lightbox__position { margin: 0; color: var(--text-muted); font-size: 0.9rem; }
.lightbox__controls { display: flex; flex-wrap: wrap; justify-content: center; gap: var(--space-2); }
</style>
