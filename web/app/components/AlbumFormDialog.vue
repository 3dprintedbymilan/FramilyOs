<script setup lang="ts">
import type { Album } from '~/utils/memories'

const props = defineProps<{ spaceId: string, album?: Album | null }>()
const open = defineModel<boolean>({ default: false })
const emit = defineEmits<{ saved: [album: Album] }>()

const { t } = useI18n()
const api = useMemoriesApi(props.spaceId)
const formId = useId()
const title = ref('')
const description = ref('')
const busy = ref(false)
const titleError = ref('')
const failure = ref('')

watch(open, (value) => {
  if (!value) return
  title.value = props.album?.title ?? ''
  description.value = props.album?.description ?? ''
  titleError.value = ''
  failure.value = ''
})

async function submit() {
  if (busy.value) return
  const trimmed = title.value.trim()
  titleError.value = ''
  failure.value = ''
  if (!trimmed) {
    titleError.value = t('memories.albums.titleRequired')
    return
  }
  busy.value = true
  try {
    const text = description.value.trim() || null
    const saved = props.album
      ? await api.updateAlbum(props.album.id, { title: trimmed, description: text, coverMediaId: props.album.coverMediaId })
      : await api.createAlbum(trimmed, text)
    open.value = false
    emit('saved', saved)
  }
  catch (caught) {
    const problem = toApiError(caught)
    if (problem.fields.title) titleError.value = problem.fields.title
    else failure.value = problem.status === 403 ? t('memories.albums.forbidden') : t('memories.albums.saveFailed')
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <BaseDialog v-model="open" :title="album ? t('memories.albums.editTitle') : t('memories.albums.createTitle')">
    <form :id="formId" class="album-form" data-testid="album-form" @submit.prevent="submit">
      <BaseInput v-model="title" :label="t('memories.albums.titleLabel')" :error="titleError" />
      <div class="field">
        <label :for="`${formId}-description`">{{ t('memories.albums.descriptionLabel') }}</label>
        <textarea :id="`${formId}-description`" v-model="description" rows="3" :maxlength="maxAlbumDescriptionLength" />
      </div>
      <p v-if="failure" class="album-form__error" role="alert">{{ failure }}</p>
    </form>
    <template #actions>
      <BaseButton variant="secondary" :disabled="busy" @click="open = false">{{ t('common.cancel') }}</BaseButton>
      <BaseButton type="submit" :form="formId" :loading="busy" data-testid="album-save">
        {{ album ? t('memories.albums.save') : t('memories.albums.create') }}
      </BaseButton>
    </template>
  </BaseDialog>
</template>

<style scoped>
.album-form { display: grid; gap: var(--space-3); min-width: min(380px, 100%); }
.field { display: grid; gap: var(--space-1); }
.field label { font-weight: 600; font-size: 0.9rem; }
.field textarea {
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  font-size: 16px;
}
.album-form__error { margin: 0; color: var(--danger); }
</style>
