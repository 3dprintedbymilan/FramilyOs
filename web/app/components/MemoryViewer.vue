<script setup lang="ts">
import type { Album, Media } from '~/utils/memories'

type Mode = 'view' | 'edit' | 'move' | 'delete' | 'removal'

const props = defineProps<{ spaceId: string, items: Media[], coverable?: boolean }>()
const index = defineModel<number | null>({ default: null })
const emit = defineEmits<{
  updated: [media: Media]
  deleted: [id: string]
  'set-cover': [media: Media]
  'near-end': []
}>()

const { t } = useI18n()
const locale = useDateLocale()
const { user } = useAuth()
const api = useMemoriesApi(props.spaceId)

const dialog = ref<HTMLDialogElement | null>(null)
const mode = ref<Mode>('view')
const busy = ref(false)
const message = ref('')
const error = ref('')
const caption = ref('')
const date = ref('')
const albumChoice = ref('')
const reason = ref('')
const albums = ref<Album[]>([])
const albumsLoaded = ref(false)

const media = computed(() => (index.value === null ? null : props.items[index.value] ?? null))
const hasPrevious = computed(() => (index.value ?? 0) > 0)
const hasNext = computed(() => index.value !== null && index.value < props.items.length - 1)
const maxDate = computed(() => toDateInput(new Date(Date.now() + 86_400_000)))
const canRemoval = computed(() => !!media.value && canRequestRemoval(media.value, user.value?.id))

watch(index, (value) => {
  const element = dialog.value
  if (element) {
    if (value !== null && !element.open) element.showModal()
    if (value === null && element.open) element.close()
  }
  if (value !== null && value >= props.items.length - 2) emit('near-end')
})

watch(() => media.value?.id, () => {
  mode.value = 'view'
  message.value = ''
  error.value = ''
})

function focusPanel() {
  void nextTick(() => {
    dialog.value?.querySelector<HTMLElement>('[data-autofocus]')?.focus()
  })
}

function setMode(next: Mode) {
  mode.value = next
  message.value = ''
  error.value = ''
  if (!media.value) return
  if (next === 'edit') {
    caption.value = media.value.caption ?? ''
    date.value = toDateInput(media.value.takenAt)
  }
  if (next === 'move') {
    albumChoice.value = media.value.albumId ?? ''
    void loadAlbums()
  }
  if (next === 'removal') reason.value = ''
  focusPanel()
}

async function loadAlbums() {
  if (albumsLoaded.value) return
  try {
    albums.value = (await api.listAlbums(null, 50)).items
    albumsLoaded.value = true
  }
  catch {
    error.value = t('memories.viewer.albumsFailed')
  }
}

function step(delta: number) {
  if (index.value === null) return
  const next = index.value + delta
  if (next >= 0 && next < props.items.length) index.value = next
}

function onArrowKey(event: KeyboardEvent) {
  if (index.value === null) return
  if (event.altKey || event.ctrlKey || event.metaKey) return
  const target = event.target as HTMLElement | null
  if (target && ['INPUT', 'TEXTAREA', 'SELECT', 'VIDEO'].includes(target.tagName)) return
  if (event.key === 'ArrowRight') {
    event.preventDefault()
    step(1)
  }
  else if (event.key === 'ArrowLeft') {
    event.preventDefault()
    step(-1)
  }
}

onMounted(() => document.addEventListener('keydown', onArrowKey))
onBeforeUnmount(() => document.removeEventListener('keydown', onArrowKey))

function onCancel(event: Event) {
  if (mode.value !== 'view') {
    event.preventDefault()
    mode.value = 'view'
  }
}

let touchStart: { x: number, y: number } | null = null
function onTouchStart(event: TouchEvent) {
  const touch = event.changedTouches[0]
  touchStart = event.touches.length === 1 && touch ? { x: touch.clientX, y: touch.clientY } : null
}
function onTouchEnd(event: TouchEvent) {
  const touch = event.changedTouches[0]
  const start = touchStart
  touchStart = null
  if (!start || !touch) return
  const dx = touch.clientX - start.x
  const dy = touch.clientY - start.y
  if (Math.abs(dx) > 50 && Math.abs(dx) > Math.abs(dy) * 1.5) step(dx < 0 ? 1 : -1)
}

function failure(caught: unknown, forbidden = 'memories.viewer.forbidden'): string {
  const status = toApiError(caught).status
  if (status === 403) return t(forbidden)
  if (status === 404) return t('memories.viewer.notFound')
  return t('memories.viewer.actionFailed')
}

async function saveEdit() {
  const current = media.value
  if (!current || busy.value) return
  const patch = buildMediaPatch(current, { caption: caption.value, date: date.value })
  if (!Object.keys(patch).length) {
    mode.value = 'view'
    return
  }
  busy.value = true
  error.value = ''
  try {
    const updated = await api.updateMedia(current.id, patch)
    mode.value = 'view'
    message.value = t('memories.viewer.saved')
    emit('updated', updated)
  }
  catch (caught) {
    error.value = failure(caught)
  }
  finally {
    busy.value = false
  }
}

async function saveMove() {
  const current = media.value
  if (!current || busy.value) return
  const patch = buildMediaPatch(current, { albumId: albumChoice.value || null })
  if (!Object.keys(patch).length) {
    mode.value = 'view'
    return
  }
  busy.value = true
  error.value = ''
  try {
    const updated = await api.updateMedia(current.id, patch)
    mode.value = 'view'
    message.value = t('memories.viewer.moved')
    emit('updated', updated)
  }
  catch (caught) {
    error.value = failure(caught)
  }
  finally {
    busy.value = false
  }
}

async function confirmDelete() {
  const current = media.value
  if (!current || busy.value || index.value === null) return
  busy.value = true
  error.value = ''
  try {
    await api.deleteMedia(current.id)
    const remaining = props.items.length - 1
    const position = index.value
    emit('deleted', current.id)
    mode.value = 'view'
    index.value = remaining <= 0 ? null : Math.min(position, remaining - 1)
  }
  catch (caught) {
    error.value = failure(caught)
  }
  finally {
    busy.value = false
  }
}

async function sendRemoval() {
  const current = media.value
  if (!current || busy.value) return
  busy.value = true
  error.value = ''
  try {
    await api.requestRemoval(current.id, reason.value.trim() || null)
    mode.value = 'view'
    message.value = t('memories.viewer.removal.sent')
  }
  catch (caught) {
    const problem = toApiError(caught)
    error.value = problem.status === 409 || problem.code === 'already_requested'
      ? t('memories.viewer.removal.already')
      : failure(caught)
  }
  finally {
    busy.value = false
  }
}

function onClose() {
  mode.value = 'view'
  index.value = null
}
</script>

<template>
  <dialog
    ref="dialog"
    class="viewer"
    :aria-label="t('memories.viewer.label')"
    data-testid="viewer"
    @close="onClose"
    @cancel="onCancel"
    @keydown="trapTab($event, dialog)"
  >
    <div v-if="media" class="viewer__layout">
      <header class="viewer__bar">
        <p class="viewer__position" aria-live="polite">{{ t('memories.viewer.position', { n: (index ?? 0) + 1, total: items.length }) }}</p>
        <BaseButton variant="secondary" data-testid="viewer-close" @click="index = null">{{ t('memories.viewer.close') }}</BaseButton>
      </header>

      <div class="viewer__stage" @touchstart.passive="onTouchStart" @touchend.passive="onTouchEnd">
        <img
          v-if="media.kind === 'Image'"
          :key="media.id"
          class="viewer__media"
          :src="media.url"
          :alt="media.caption ?? t('memories.viewer.imageAlt', { date: formatTakenAt(media.takenAt, locale) })"
          data-testid="viewer-image"
        >
        <video
          v-else
          :key="media.id"
          class="viewer__media"
          :src="media.url"
          :poster="media.thumbnailUrl ?? undefined"
          controls
          playsinline
          preload="metadata"
          :aria-label="media.caption ?? t('memories.viewer.videoAlt', { date: formatTakenAt(media.takenAt, locale) })"
          data-testid="viewer-video"
        />
        <button type="button" class="viewer__nav viewer__nav--prev" :disabled="!hasPrevious" :aria-label="t('memories.viewer.previous')" data-testid="viewer-prev" @click="step(-1)">
          <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><path d="M15 5l-7 7 7 7" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round" /></svg>
        </button>
        <button type="button" class="viewer__nav viewer__nav--next" :disabled="!hasNext" :aria-label="t('memories.viewer.next')" data-testid="viewer-next" @click="step(1)">
          <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true"><path d="M9 5l7 7-7 7" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round" /></svg>
        </button>
      </div>

      <section class="viewer__panel" :aria-label="t('memories.viewer.details')">
        <p v-if="media.caption" class="viewer__caption" data-testid="viewer-caption">{{ media.caption }}</p>
        <p v-else class="viewer__caption viewer__caption--empty" data-testid="viewer-caption">{{ t('memories.viewer.noCaption') }}</p>
        <p class="viewer__meta">
          <time :datetime="media.takenAt" data-testid="viewer-date">{{ formatTakenAt(media.takenAt, locale) }}</time>
          <span>{{ t('memories.viewer.addedBy', { name: media.uploadedBy.displayName }) }}</span>
        </p>

        <p v-if="message" class="viewer__message" role="status" data-testid="viewer-message">{{ message }}</p>
        <p v-if="error" class="viewer__error" role="alert" data-testid="viewer-error">{{ error }}</p>

        <div v-if="mode === 'view'" class="viewer__actions">
          <BaseButton v-if="media.canManage" variant="secondary" data-testid="action-edit" @click="setMode('edit')">{{ t('memories.viewer.edit') }}</BaseButton>
          <BaseButton v-if="media.canManage" variant="secondary" data-testid="action-move" @click="setMode('move')">{{ t('memories.viewer.move') }}</BaseButton>
          <BaseButton v-if="coverable && media.canManage && media.kind === 'Image'" variant="secondary" data-testid="action-cover" @click="emit('set-cover', media)">{{ t('memories.viewer.setCover') }}</BaseButton>
          <BaseButton v-if="canRemoval" variant="secondary" data-testid="action-removal" @click="setMode('removal')">{{ t('memories.viewer.removal.action') }}</BaseButton>
          <BaseButton v-if="media.canManage" variant="secondary" data-testid="action-delete" @click="setMode('delete')">{{ t('memories.viewer.delete') }}</BaseButton>
        </div>

        <form v-else-if="mode === 'edit'" class="viewer__form" data-testid="edit-form" @submit.prevent="saveEdit">
          <div class="field">
            <label for="viewer-caption">{{ t('memories.viewer.captionLabel') }}</label>
            <textarea id="viewer-caption" v-model="caption" rows="3" :maxlength="maxCaptionLength" data-autofocus />
          </div>
          <div class="field">
            <label for="viewer-date">{{ t('memories.viewer.dateLabel') }}</label>
            <input id="viewer-date" v-model="date" type="date" :max="maxDate" required>
          </div>
          <div class="viewer__actions">
            <BaseButton type="submit" :loading="busy">{{ t('memories.viewer.save') }}</BaseButton>
            <BaseButton variant="secondary" :disabled="busy" @click="setMode('view')">{{ t('common.cancel') }}</BaseButton>
          </div>
        </form>

        <form v-else-if="mode === 'move'" class="viewer__form" data-testid="move-form" @submit.prevent="saveMove">
          <div class="field">
            <label for="viewer-album">{{ t('memories.viewer.albumLabel') }}</label>
            <select id="viewer-album" v-model="albumChoice" data-autofocus>
              <option value="">{{ t('memories.viewer.noAlbum') }}</option>
              <option v-for="album in albums" :key="album.id" :value="album.id">{{ album.title }}</option>
            </select>
          </div>
          <div class="viewer__actions">
            <BaseButton type="submit" :loading="busy">{{ t('memories.viewer.save') }}</BaseButton>
            <BaseButton variant="secondary" :disabled="busy" @click="setMode('view')">{{ t('common.cancel') }}</BaseButton>
          </div>
        </form>

        <div v-else-if="mode === 'delete'" class="viewer__form" role="alertdialog" :aria-label="t('memories.viewer.deleteTitle')" data-testid="delete-confirm">
          <p class="viewer__confirm">{{ t('memories.viewer.deleteText') }}</p>
          <div class="viewer__actions">
            <BaseButton :loading="busy" data-autofocus data-testid="delete-confirm-button" @click="confirmDelete">{{ t('memories.viewer.deleteConfirm') }}</BaseButton>
            <BaseButton variant="secondary" :disabled="busy" @click="setMode('view')">{{ t('common.cancel') }}</BaseButton>
          </div>
        </div>

        <form v-else-if="mode === 'removal'" class="viewer__form" data-testid="removal-form" @submit.prevent="sendRemoval">
          <p class="viewer__confirm">{{ t('memories.viewer.removal.hint') }}</p>
          <div class="field">
            <label for="viewer-reason">{{ t('memories.viewer.removal.reasonLabel') }}</label>
            <textarea id="viewer-reason" v-model="reason" rows="2" :maxlength="maxRemovalReasonLength" data-autofocus />
          </div>
          <div class="viewer__actions">
            <BaseButton type="submit" :loading="busy">{{ t('memories.viewer.removal.send') }}</BaseButton>
            <BaseButton variant="secondary" :disabled="busy" @click="setMode('view')">{{ t('common.cancel') }}</BaseButton>
          </div>
        </form>
      </section>
    </div>
  </dialog>
</template>

<style scoped>
.viewer {
  width: 100vw;
  max-width: none;
  height: 100vh;
  height: 100dvh;
  max-height: none;
  margin: 0;
  padding: 0;
  border: 0;
  background: #0c0814;
  color: #f4eefb;
  overflow: hidden;
}
.viewer::backdrop { background: #0c0814; }
.viewer__layout {
  display: grid;
  grid-template-rows: auto minmax(0, 1fr) auto;
  height: 100%;
  padding-top: env(safe-area-inset-top);
  padding-left: env(safe-area-inset-left);
  padding-right: env(safe-area-inset-right);
}
.viewer__bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  padding: var(--space-2) var(--space-4);
}
.viewer__position { margin: 0; color: #cfc4e0; font-size: 0.9rem; }
.viewer__stage {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 0;
  padding: 0 var(--space-2);
}
.viewer__media {
  display: block;
  max-width: 100%;
  max-height: 100%;
  width: auto;
  height: auto;
  object-fit: contain;
}
.viewer__nav {
  position: absolute;
  top: 50%;
  transform: translateY(-50%);
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 44px;
  height: 44px;
  padding: 0;
  border: 0;
  border-radius: 50%;
  background: rgb(10 6 18 / 70%);
  color: #fff;
  cursor: pointer;
}
.viewer__nav:disabled { opacity: 0.35; cursor: default; }
.viewer__nav--prev { left: var(--space-2); }
.viewer__nav--next { right: var(--space-2); }
.viewer__panel {
  display: grid;
  gap: var(--space-3);
  align-content: start;
  max-height: 46dvh;
  overflow-y: auto;
  padding: var(--space-4) var(--space-4) max(var(--space-4), env(safe-area-inset-bottom));
  background: var(--surface);
  color: var(--text);
}
.viewer__caption { margin: 0; overflow-wrap: anywhere; white-space: pre-wrap; }
.viewer__caption--empty { color: var(--text-muted); font-style: italic; }
.viewer__meta { display: flex; flex-wrap: wrap; gap: var(--space-1) var(--space-4); margin: 0; color: var(--text-muted); font-size: 0.9rem; }
.viewer__message { margin: 0; color: var(--success); }
.viewer__error { margin: 0; color: var(--danger); }
.viewer__confirm { margin: 0; }
.viewer__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.viewer__form { display: grid; gap: var(--space-3); }
.field { display: grid; gap: var(--space-1); }
.field label { font-weight: 600; font-size: 0.9rem; }
.field textarea,
.field input,
.field select {
  min-height: 44px;
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  font-size: 16px;
}
@media (min-width: 1024px) {
  .viewer__layout {
    grid-template-columns: minmax(0, 1fr) 360px;
    grid-template-rows: auto minmax(0, 1fr);
  }
  .viewer__bar { grid-column: 1 / -1; }
  .viewer__panel { max-height: none; height: 100%; padding-bottom: var(--space-4); }
}
</style>
