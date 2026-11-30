<script setup lang="ts">
import type { Post } from '~/utils/feed'

interface Attachment {
  id: number
  file: File
  contentType: string
  previewUrl: string
  status: 'ready' | 'uploading' | 'done' | 'failed'
  progress: number
  key: string | null
}

const props = defineProps<{ spaceId: string }>()
const emit = defineEmits<{ created: [post: Post] }>()

const { t } = useI18n()
const feedApi = useFeedApi(props.spaceId)

const text = ref('')
const attachments = ref<Attachment[]>([])
const notices = ref<string[]>([])
const busy = ref(false)
const failure = ref('')
const picker = ref<HTMLInputElement | null>(null)
const textarea = ref<HTMLTextAreaElement | null>(null)
let nextId = 1

const overLimit = computed(() => text.value.length > maxPostLength)
const hasContent = computed(() => text.value.trim().length > 0 || attachments.value.length > 0)
const canPost = computed(() => hasContent.value && !overLimit.value && !busy.value)

function onPick(event: Event) {
  const input = event.target as HTMLInputElement
  const files = Array.from(input.files ?? [])
  input.value = ''
  const { accepted, issues } = validateImages(attachments.value.length, files)
  notices.value = issues.map((issue) => {
    if (issue.reason === 'size') return t('feed.validation.tooLarge', { name: issue.name })
    if (issue.reason === 'count') return t('feed.validation.tooMany', { max: maxImages, name: issue.name })
    return t('feed.validation.wrongType', { name: issue.name })
  })
  for (const { file, contentType } of accepted) {
    attachments.value.push({
      id: nextId++,
      file,
      contentType,
      previewUrl: URL.createObjectURL(file),
      status: 'ready',
      progress: 0,
      key: null,
    })
  }
}

function remove(attachment: Attachment) {
  if (busy.value) return
  URL.revokeObjectURL(attachment.previewUrl)
  attachments.value = attachments.value.filter((item) => item.id !== attachment.id)
  notices.value = []
  textarea.value?.focus()
}

function reset() {
  for (const attachment of attachments.value) URL.revokeObjectURL(attachment.previewUrl)
  attachments.value = []
  text.value = ''
  notices.value = []
  failure.value = ''
}

async function submit() {
  if (!canPost.value) return
  busy.value = true
  failure.value = ''
  try {
    for (const attachment of attachments.value) {
      if (attachment.status === 'done' && attachment.key) continue
      attachment.status = 'uploading'
      attachment.progress = 0
      try {
        attachment.key = await feedApi.uploadImage(attachment.file, attachment.contentType, (fraction) => {
          attachment.progress = fraction
        })
        attachment.status = 'done'
      }
      catch {
        attachment.status = 'failed'
        failure.value = t('feed.composer.uploadFailed', { name: attachment.file.name })
        return
      }
    }
    const keys = attachments.value.map((attachment) => attachment.key!).filter(Boolean)
    try {
      const post = await feedApi.createPost(text.value.trim(), keys)
      reset()
      emit('created', post)
    }
    catch (caught) {
      const api = toApiError(caught)
      failure.value = api.fields.text || api.fields.imageKeys || t('feed.composer.postFailed')
    }
  }
  finally {
    busy.value = false
  }
}

onBeforeUnmount(() => {
  for (const attachment of attachments.value) URL.revokeObjectURL(attachment.previewUrl)
})
</script>

<template>
  <BaseCard class="composer" data-testid="composer">
    <form @submit.prevent="submit">
      <label for="composer-text" class="composer__label">{{ t('feed.composer.label') }}</label>
      <textarea
        id="composer-text"
        ref="textarea"
        v-model="text"
        class="composer__text"
        rows="3"
        :placeholder="t('feed.composer.placeholder')"
        :aria-invalid="overLimit"
        aria-describedby="composer-counter"
        :disabled="busy"
      />
      <p id="composer-counter" class="composer__counter" :class="{ 'is-over': overLimit }" :aria-live="overLimit ? 'polite' : 'off'">
        {{ t('feed.composer.counter', { n: text.length, max: maxPostLength }) }}
      </p>

      <ul v-if="attachments.length" class="composer__previews" :aria-label="t('feed.composer.previews')">
        <li v-for="attachment in attachments" :key="attachment.id" class="preview" data-testid="attachment">
          <img :src="attachment.previewUrl" :alt="attachment.file.name">
          <span class="preview__name">{{ attachment.file.name }}</span>
          <span v-if="attachment.status === 'uploading'" class="preview__status" role="status">
            {{ t('feed.composer.uploading', { name: attachment.file.name, percent: Math.round(attachment.progress * 100) }) }}
          </span>
          <span v-else-if="attachment.status === 'done'" class="preview__status">{{ t('feed.composer.uploaded') }}</span>
          <button
            type="button"
            class="preview__remove"
            :disabled="busy"
            :aria-label="t('feed.composer.removeImage', { name: attachment.file.name })"
            @click="remove(attachment)"
          >
            <span aria-hidden="true">&times;</span>
          </button>
        </li>
      </ul>

      <ul v-if="notices.length" class="composer__notices" data-testid="composer-notices">
        <li v-for="notice in notices" :key="notice" role="alert">{{ notice }}</li>
      </ul>

      <div class="composer__bar">
        <input
          ref="picker"
          type="file"
          class="visually-hidden"
          accept="image/jpeg,image/png,image/webp,image/heic,image/heif,.heic,.heif"
          multiple
          data-testid="image-input"
          tabindex="-1"
          aria-hidden="true"
          @change="onPick"
        >
        <BaseButton variant="secondary" :disabled="busy || attachments.length >= maxImages" @click="picker?.click()">{{ t('feed.composer.addImages') }}</BaseButton>
        <span class="composer__hint">{{ t('feed.composer.imagesHint', { max: maxImages }) }}</span>
        <BaseButton type="submit" class="composer__post" :loading="busy" :disabled="!canPost">
          {{ busy ? t('feed.composer.posting') : t('feed.composer.post') }}
        </BaseButton>
      </div>

      <div v-if="failure" class="composer__failure" role="alert">
        <span>{{ failure }}</span>
        <BaseButton variant="secondary" :disabled="busy" @click="submit">{{ t('feed.composer.retry') }}</BaseButton>
      </div>
    </form>
  </BaseCard>
</template>

<style scoped>
form { display: grid; gap: var(--space-3); }
.composer__label { font-weight: 600; }
.composer__text {
  width: 100%;
  padding: var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  resize: vertical;
}
.composer__text[aria-invalid='true'] { border-color: var(--danger); }
.composer__counter { margin: 0; text-align: right; color: var(--text-muted); font-size: 0.85rem; }
.composer__counter.is-over { color: var(--danger); font-weight: 700; }
.composer__previews { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(auto-fill, minmax(120px, 1fr)); gap: var(--space-3); }
.preview { position: relative; display: grid; gap: var(--space-1); font-size: 0.8rem; color: var(--text-muted); }
.preview img { width: 100%; aspect-ratio: 1; object-fit: cover; border-radius: var(--radius-sm); background: var(--surface-2); }
.preview__name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.preview__remove {
  position: absolute;
  top: var(--space-1);
  right: var(--space-1);
  width: 44px;
  height: 44px;
  border-radius: 50%;
  border: 0;
  background: rgb(10 6 18 / 75%);
  color: #fff;
  font-size: 1.4rem;
  cursor: pointer;
}
.composer__notices { margin: 0; padding-left: var(--space-4); color: var(--danger); font-size: 0.9rem; }
.composer__bar { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.composer__hint { color: var(--text-muted); font-size: 0.85rem; flex: 1 1 100%; }
@media (min-width: 640px) {
  .composer__hint { flex: 1; min-width: 160px; }
}
.composer__failure { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); color: var(--danger); }
</style>
