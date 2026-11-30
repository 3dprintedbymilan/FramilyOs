<script setup lang="ts">
import type { Album, MediaKind } from '~/utils/memories'
import type { MediaProbe } from '~/utils/mediaProbe'

type ItemStatus = 'ready' | 'queued' | 'uploading' | 'done' | 'failed'

interface Item {
  id: number
  file: File
  contentType: string
  kind: MediaKind
  previewUrl: string
  previewFailed: boolean
  caption: string
  date: string
  takenAt: string
  dateTouched: boolean
  albumId: string
  status: ItemStatus
  progress: number
  error: string
  key: string | null
  thumbKey: string | null
  probe: MediaProbe | null
  controller: AbortController | null
}

const props = defineProps<{ spaceId: string, albumId?: string }>()
const open = defineModel<boolean>({ default: false })
const emit = defineEmits<{ finished: [count: number] }>()

const { t } = useI18n()
const api = useMemoriesApi(props.spaceId)
const uploader = useMediaUpload(props.spaceId)
const pool = createUploadPool(uploadConcurrency)

const dialog = ref<HTMLDialogElement | null>(null)
const picker = ref<HTMLInputElement | null>(null)
const camera = ref<HTMLInputElement | null>(null)
const items = ref<Item[]>([])
const notices = ref<string[]>([])
const albums = ref<Album[]>([])
const uploadedCount = ref(0)
let albumsLoaded = false
let nextId = 1

const maxDate = computed(() => toDateInput(new Date(Date.now() + 86_400_000)))
const readyItems = computed(() => items.value.filter((item) => item.status === 'ready'))
const busy = computed(() => items.value.some((item) => item.status === 'queued' || item.status === 'uploading'))
const doneCount = computed(() => items.value.filter((item) => item.status === 'done').length)
const failedCount = computed(() => items.value.filter((item) => item.status === 'failed').length)
const started = computed(() => doneCount.value + failedCount.value > 0 || busy.value)
const allDone = computed(() => items.value.length > 0 && doneCount.value === items.value.length)

watch(open, (value) => {
  const element = dialog.value
  if (!element) return
  if (value && !element.open) {
    element.showModal()
    void loadAlbums()
  }
  if (!value && element.open) element.close()
})

async function loadAlbums() {
  if (albumsLoaded) return
  try {
    albums.value = (await api.listAlbums(null, 50)).items
    albumsLoaded = true
  }
  catch {
    albums.value = []
  }
}

function onPick(event: Event) {
  const input = event.target as HTMLInputElement
  const files = Array.from(input.files ?? [])
  input.value = ''
  const { accepted, issues } = validateMemoryFiles(files)
  notices.value = issues.map((issue) => t(`memories.upload.validation.${issue.reason}`, { name: issue.name }))
  for (const { file, contentType, kind } of accepted) {
    const modified = clampTakenAt(new Date(file.lastModified || Date.now()))
    const item = reactive<Item>({
      id: nextId++,
      file,
      contentType,
      kind,
      previewUrl: URL.createObjectURL(file),
      previewFailed: false,
      caption: '',
      date: toDateInput(modified),
      takenAt: modified.toISOString(),
      dateTouched: false,
      albumId: props.albumId ?? '',
      status: 'ready',
      progress: 0,
      error: '',
      key: null,
      thumbKey: null,
      probe: null,
      controller: null,
    })
    items.value.push(item)
    void readExifDateFromFile(file).then((exif) => {
      if (!exif || item.dateTouched) return
      const clamped = clampTakenAt(exif)
      item.takenAt = clamped.toISOString()
      item.date = toDateInput(clamped)
    })
  }
}

function removeItem(item: Item) {
  if (item.status === 'queued' || item.status === 'uploading') return
  URL.revokeObjectURL(item.previewUrl)
  items.value = items.value.filter((existing) => existing.id !== item.id)
  notices.value = []
}

function describe(caught: unknown, uploaded: boolean): string {
  const problem = toApiError(caught)
  const field = Object.values(problem.fields)[0]
  if (field) return field
  return uploaded ? t('memories.upload.registerFailed') : t('memories.upload.uploadFailed')
}

async function process(item: Item) {
  const controller = new AbortController()
  const { signal } = controller
  item.controller = controller
  item.status = 'uploading'
  item.progress = 0
  item.error = ''
  try {
    if (!item.key) {
      item.probe ??= await probeMedia(item.file, item.kind)
      if (signal.aborted) throw new Error('aborted')
      if (item.probe.thumbnail && !item.thumbKey) {
        try {
          item.thumbKey = await uploader.upload(item.probe.thumbnail, 'image/jpeg', () => undefined, { purpose: 'memory-thumbnail', signal })
        }
        catch {
          if (signal.aborted) throw new Error('aborted')
        }
      }
      item.key = await uploader.upload(item.file, item.contentType, (fraction) => {
        item.progress = fraction
      }, { purpose: 'memory', signal })
    }
    const probe = item.probe
    await api.createMedia({
      key: item.key,
      ...(item.thumbKey ? { thumbnailKey: item.thumbKey } : {}),
      contentType: item.contentType,
      sizeBytes: item.file.size,
      ...(item.caption.trim() ? { caption: item.caption.trim() } : {}),
      takenAt: takenAtFor(item.takenAt, item.date),
      ...(item.albumId ? { albumId: item.albumId } : {}),
      ...(probe?.width && probe.height ? { width: probe.width, height: probe.height } : {}),
      ...(item.kind === 'Video' && probe?.durationSeconds !== null && probe?.durationSeconds !== undefined ? { durationSeconds: probe.durationSeconds } : {}),
    })
    item.status = 'done'
    uploadedCount.value += 1
  }
  catch (caught) {
    if (signal.aborted) {
      item.status = 'ready'
      item.progress = 0
    }
    else {
      item.status = 'failed'
      item.error = describe(caught, item.key !== null)
    }
  }
  finally {
    item.controller = null
  }
}

function enqueue(item: Item) {
  item.status = 'queued'
  item.error = ''
  void pool.run(() => process(item)).then((ran) => {
    if (!ran && item.status === 'queued') item.status = 'ready'
  })
}

function startAll() {
  for (const item of readyItems.value) enqueue(item)
}

function cancelAll() {
  pool.cancelPending()
  for (const item of items.value) item.controller?.abort()
}

function reset() {
  for (const item of items.value) URL.revokeObjectURL(item.previewUrl)
  items.value = []
  notices.value = []
}

function onCancel(event: Event) {
  if (busy.value) event.preventDefault()
}

function onClose() {
  const count = uploadedCount.value
  uploadedCount.value = 0
  open.value = false
  reset()
  if (count > 0) emit('finished', count)
}

onBeforeUnmount(() => {
  cancelAll()
  for (const item of items.value) URL.revokeObjectURL(item.previewUrl)
})
</script>

<template>
  <dialog ref="dialog" class="uploader" :aria-label="t('memories.upload.title')" data-testid="uploader" @cancel="onCancel" @close="onClose" @keydown="trapTab($event, dialog)">
    <div class="uploader__layout">
      <header class="uploader__header">
        <h2>{{ t('memories.upload.title') }}</h2>
        <BaseButton variant="secondary" :disabled="busy" data-testid="uploader-close" @click="open = false">
          {{ allDone ? t('memories.upload.done') : t('memories.upload.close') }}
        </BaseButton>
      </header>

      <div class="uploader__body">
        <div class="uploader__pick">
          <input ref="picker" type="file" class="visually-hidden" :accept="memoryAccept" multiple tabindex="-1" aria-hidden="true" data-testid="memory-input" @change="onPick">
          <input ref="camera" type="file" class="visually-hidden" accept="image/*,video/*" capture="environment" tabindex="-1" aria-hidden="true" data-testid="camera-input" @change="onPick">
          <BaseButton @click="picker?.click()">{{ t('memories.upload.choose') }}</BaseButton>
          <BaseButton variant="secondary" @click="camera?.click()">{{ t('memories.upload.camera') }}</BaseButton>
          <p class="uploader__hint">{{ t('memories.upload.hint') }}</p>
        </div>

        <ul v-if="notices.length" class="uploader__notices" data-testid="uploader-notices">
          <li v-for="notice in notices" :key="notice" role="alert">{{ notice }}</li>
        </ul>

        <p v-if="!items.length" class="uploader__empty">{{ t('memories.upload.empty') }}</p>

        <ul v-else class="cards" :aria-label="t('memories.upload.files')">
          <li v-for="item in items" :key="item.id" class="card" data-testid="upload-card">
            <div class="card__preview">
              <img
                v-if="item.kind === 'Image' && !item.previewFailed"
                :src="item.previewUrl"
                :alt="t('memories.upload.preview', { name: item.file.name })"
                @error="item.previewFailed = true"
              >
              <video
                v-else-if="item.kind === 'Video'"
                :src="item.previewUrl"
                muted
                playsinline
                preload="metadata"
                :aria-label="t('memories.upload.preview', { name: item.file.name })"
              />
              <span v-else class="card__nopreview">{{ t('memories.upload.noPreview') }}</span>
            </div>
            <div class="card__fields">
              <p class="card__name">{{ item.file.name }}</p>
              <div class="field">
                <label :for="`caption-${item.id}`">{{ t('memories.upload.caption') }}</label>
                <textarea
                  :id="`caption-${item.id}`"
                  v-model="item.caption"
                  rows="2"
                  :maxlength="maxCaptionLength"
                  :placeholder="t('memories.upload.captionPlaceholder')"
                  :disabled="item.status === 'queued' || item.status === 'uploading' || item.status === 'done'"
                />
              </div>
              <div class="card__row">
                <div class="field">
                  <label :for="`date-${item.id}`">{{ t('memories.upload.date') }}</label>
                  <input
                    :id="`date-${item.id}`"
                    v-model="item.date"
                    type="date"
                    :max="maxDate"
                    :disabled="item.status === 'queued' || item.status === 'uploading' || item.status === 'done'"
                    @input="item.dateTouched = true"
                  >
                </div>
                <div class="field">
                  <label :for="`album-${item.id}`">{{ t('memories.upload.album') }}</label>
                  <select :id="`album-${item.id}`" v-model="item.albumId" :disabled="item.status === 'queued' || item.status === 'uploading' || item.status === 'done'">
                    <option value="">{{ t('memories.upload.noAlbum') }}</option>
                    <option v-for="album in albums" :key="album.id" :value="album.id">{{ album.title }}</option>
                  </select>
                </div>
              </div>
              <div class="card__status" data-testid="upload-status" :data-status="item.status">
                <progress v-if="item.status === 'uploading'" :value="item.progress" max="1" :aria-label="t('memories.upload.progressLabel', { name: item.file.name })" />
                <span v-if="item.status === 'uploading'" role="status">{{ t('memories.upload.status.uploading', { percent: Math.round(item.progress * 100) }) }}</span>
                <span v-else-if="item.status === 'queued'">{{ t('memories.upload.status.queued') }}</span>
                <span v-else-if="item.status === 'done'" class="card__ok">{{ t('memories.upload.status.done') }}</span>
                <span v-else-if="item.status === 'failed'" class="card__bad" role="alert">{{ item.error }}</span>
              </div>
              <div class="card__actions">
                <BaseButton v-if="item.status === 'failed'" variant="secondary" :aria-label="t('memories.upload.retryName', { name: item.file.name })" data-testid="upload-retry" @click="enqueue(item)">
                  {{ t('memories.upload.retry') }}
                </BaseButton>
                <BaseButton
                  v-if="item.status === 'ready' || item.status === 'failed'"
                  variant="ghost"
                  :aria-label="t('memories.upload.remove', { name: item.file.name })"
                  @click="removeItem(item)"
                >
                  {{ t('memories.upload.removeShort') }}
                </BaseButton>
              </div>
            </div>
          </li>
        </ul>
      </div>

      <footer class="uploader__footer">
        <p v-if="started" class="uploader__summary" role="status" data-testid="upload-summary">
          <template v-if="allDone && !busy">{{ t('memories.upload.allDone', { total: doneCount }) }}</template>
          <template v-else-if="failedCount && !busy">{{ t('memories.upload.partial', { done: doneCount, failed: failedCount }) }}</template>
          <template v-else>{{ t('memories.upload.summary', { done: doneCount, total: items.length }) }}</template>
        </p>
        <BaseButton v-if="busy" variant="secondary" data-testid="upload-cancel" @click="cancelAll">{{ t('memories.upload.cancel') }}</BaseButton>
        <BaseButton :disabled="!readyItems.length" data-testid="upload-start" @click="startAll">
          {{ t('memories.upload.start', { count: readyItems.length }) }}
        </BaseButton>
      </footer>
    </div>
  </dialog>
</template>

<style scoped>
.uploader {
  width: min(760px, 100vw);
  max-width: 100vw;
  height: 100vh;
  height: 100dvh;
  max-height: none;
  margin: 0 auto;
  padding: 0;
  border: 0;
  background: var(--surface);
  color: var(--text);
}
@media (min-width: 768px) {
  .uploader {
    height: min(90dvh, 900px);
    margin: auto;
    border: 1px solid var(--border);
    border-radius: var(--radius-lg);
    box-shadow: var(--shadow);
  }
}
.uploader::backdrop { background: rgb(10 6 18 / 70%); }
.uploader__layout {
  display: grid;
  grid-template-rows: auto minmax(0, 1fr) auto;
  height: 100%;
}
.uploader__header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  padding: max(var(--space-3), env(safe-area-inset-top)) var(--space-4) var(--space-3);
  border-bottom: 1px solid var(--border);
}
.uploader__header h2 { margin: 0; }
.uploader__body { display: grid; gap: var(--space-4); align-content: start; overflow-y: auto; padding: var(--space-4); }
.uploader__pick { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); }
.uploader__hint { flex: 1 1 100%; margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.uploader__empty { margin: 0; color: var(--text-muted); text-align: center; padding: var(--space-5) 0; }
.uploader__notices { margin: 0; padding-left: var(--space-4); color: var(--danger); font-size: 0.9rem; }
.uploader__footer {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: flex-end;
  gap: var(--space-2) var(--space-3);
  padding: var(--space-3) var(--space-4) max(var(--space-3), env(safe-area-inset-bottom));
  border-top: 1px solid var(--border);
}
.uploader__summary { flex: 1 1 100%; margin: 0; font-size: 0.9rem; color: var(--text-muted); }
.cards { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); }
.card { display: grid; gap: var(--space-3); padding: var(--space-3); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface-2); }
@media (min-width: 560px) {
  .card { grid-template-columns: 180px minmax(0, 1fr); }
}
.card__preview { display: flex; align-items: flex-start; justify-content: center; }
.card__preview img,
.card__preview video { display: block; max-width: 100%; max-height: 200px; width: auto; height: auto; object-fit: contain; border-radius: var(--radius-sm); }
.card__nopreview { color: var(--text-muted); font-size: 0.85rem; padding: var(--space-4) 0; }
.card__fields { display: grid; gap: var(--space-3); min-width: 0; }
.card__name { margin: 0; font-weight: 600; overflow-wrap: anywhere; }
.card__row { display: grid; gap: var(--space-3); grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); }
.card__status { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); font-size: 0.9rem; color: var(--text-muted); }
.card__status progress { flex: 1 1 120px; min-width: 0; height: 10px; }
.card__ok { color: var(--success); font-weight: 600; }
.card__bad { color: var(--danger); }
.card__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field label { font-weight: 600; font-size: 0.9rem; }
.field textarea,
.field input,
.field select {
  min-height: 44px;
  width: 100%;
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface);
  color: var(--text);
  font: inherit;
  font-size: 16px;
}
</style>
