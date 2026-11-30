<script setup lang="ts">
import type { Album, Media } from '~/utils/memories'

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const albumId = String(route.params.albumId)
const { space, loading, notFound, failed, reload } = useSpace(id)
const api = useMemoriesApi(id)

const album = ref<Album | null>(null)
const albumLoading = ref(true)
const albumMissing = ref(false)
const albumFailed = ref(false)
const editing = ref(false)
const deleting = ref(false)
const deleteMedia = ref(false)
const deleteBusy = ref(false)
const deleteError = ref('')
const uploading = ref(false)
const notice = ref('')
const timeline = ref<{ reload: () => Promise<void> } | null>(null)

const enabled = computed(() => !!space.value?.modules.find((module) => module.key === 'memories' && module.enabled))
useHead({ title: computed(() => album.value?.title ?? t('nav.memories')) })

async function loadAlbum() {
  albumLoading.value = true
  albumMissing.value = false
  albumFailed.value = false
  try {
    album.value = await api.getAlbum(albumId)
  }
  catch (caught) {
    if (toApiError(caught).status === 404) albumMissing.value = true
    else albumFailed.value = true
  }
  finally {
    albumLoading.value = false
  }
}

onMounted(() => {
  void loadAlbum()
})

async function refreshAlbum() {
  try {
    album.value = await api.getAlbum(albumId)
  }
  catch {
    // keep what is on screen
  }
}

async function onSetCover(media: Media) {
  if (!album.value) return
  notice.value = ''
  try {
    album.value = await api.updateAlbum(album.value.id, {
      title: album.value.title,
      description: album.value.description,
      coverMediaId: media.id,
    })
    notice.value = t('memories.albums.coverSet')
  }
  catch {
    notice.value = t('memories.albums.coverFailed')
  }
}

function openDelete() {
  deleteMedia.value = false
  deleteError.value = ''
  deleting.value = true
}

async function confirmDelete() {
  if (!album.value || deleteBusy.value) return
  deleteBusy.value = true
  deleteError.value = ''
  try {
    await api.deleteAlbum(album.value.id, deleteMedia.value)
    deleting.value = false
    await navigateTo(`/spaces/${id}/memories?tab=albums`)
  }
  catch {
    deleteError.value = t('memories.albums.deleteFailed')
  }
  finally {
    deleteBusy.value = false
  }
}

function onUploadFinished() {
  void timeline.value?.reload()
  void refreshAlbum()
}
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <BaseCard v-if="space && !enabled" data-testid="module-disabled">
      <EmptyState :title="t('spaces.moduleDisabledTitle')" :hint="t('spaces.moduleDisabledHint')">
        <NuxtLink :to="`/spaces/${id}`">{{ t('spaces.overview') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <template v-else-if="space">
      <NuxtLink :to="`/spaces/${id}/memories?tab=albums`" class="back" data-testid="back-to-albums">{{ t('memories.albums.back') }}</NuxtLink>
      <LoadingState v-if="albumLoading" />
      <BaseCard v-else-if="albumMissing" data-testid="album-not-found">
        <EmptyState :title="t('memories.albums.notFoundTitle')" :hint="t('memories.albums.notFoundHint')" />
      </BaseCard>
      <BaseCard v-else-if="albumFailed || !album"><ErrorState @retry="loadAlbum" /></BaseCard>
      <template v-else>
        <header class="album-head">
          <div class="album-head__text">
            <h2 data-testid="album-title">{{ album.title }}</h2>
            <p v-if="album.description" class="album-head__description" data-testid="album-description">{{ album.description }}</p>
            <p class="album-head__count" data-testid="album-count">{{ t('memories.albums.count', album.mediaCount) }}</p>
          </div>
          <div class="album-head__actions">
            <BaseButton data-testid="album-add" @click="uploading = true">{{ t('memories.albums.addPhotos') }}</BaseButton>
            <BaseButton v-if="album.canManage" variant="secondary" data-testid="album-edit" @click="editing = true">{{ t('memories.albums.edit') }}</BaseButton>
            <BaseButton v-if="album.canManage" variant="secondary" data-testid="album-delete" @click="openDelete">{{ t('memories.albums.delete') }}</BaseButton>
          </div>
        </header>
        <p v-if="notice" class="notice" role="status" data-testid="album-notice">{{ notice }}</p>

        <MemoryTimeline
          ref="timeline"
          :space-id="id"
          :album-id="albumId"
          flat
          :coverable="album.canManage"
          :empty-title="t('memories.albums.emptyAlbumTitle')"
          :empty-hint="t('memories.albums.emptyAlbumHint')"
          @changed="refreshAlbum"
          @set-cover="onSetCover"
        />

        <MemoryUploader v-model="uploading" :space-id="id" :album-id="albumId" @finished="onUploadFinished" />
        <AlbumFormDialog v-model="editing" :space-id="id" :album="album" @saved="album = $event" />

        <BaseDialog v-model="deleting" :title="t('memories.albums.deleteTitle')">
          <div class="delete" data-testid="album-delete-dialog">
            <p>{{ t('memories.albums.deleteText', { title: album.title }) }}</p>
            <fieldset class="delete__choice">
              <legend class="visually-hidden">{{ t('memories.albums.deleteChoice') }}</legend>
              <label class="delete__option">
                <input v-model="deleteMedia" type="radio" name="delete-media" :value="false" data-testid="delete-keep">
                <span>{{ t('memories.albums.deleteKeep') }}</span>
              </label>
              <label class="delete__option">
                <input v-model="deleteMedia" type="radio" name="delete-media" :value="true" data-testid="delete-media">
                <span>{{ t('memories.albums.deleteWithMedia') }}</span>
              </label>
            </fieldset>
            <p v-if="deleteError" class="delete__error" role="alert">{{ deleteError }}</p>
          </div>
          <template #actions>
            <BaseButton variant="secondary" :disabled="deleteBusy" @click="deleting = false">{{ t('common.cancel') }}</BaseButton>
            <BaseButton :loading="deleteBusy" data-testid="album-delete-confirm" @click="confirmDelete">{{ t('memories.albums.deleteConfirm') }}</BaseButton>
          </template>
        </BaseDialog>
      </template>
    </template>
  </SpaceShell>
</template>

<style scoped>
.back { display: inline-flex; align-items: center; min-height: 44px; justify-self: start; color: var(--text-muted); font-size: 0.9rem; }
.album-head { display: flex; flex-wrap: wrap; align-items: flex-start; justify-content: space-between; gap: var(--space-4); }
.album-head__text { min-width: 0; flex: 1 1 260px; }
.album-head__text h2 { margin: 0 0 var(--space-1); overflow-wrap: anywhere; }
.album-head__description { margin: 0 0 var(--space-1); color: var(--text-muted); overflow-wrap: anywhere; white-space: pre-wrap; }
.album-head__count { margin: 0; color: var(--text-muted); font-size: 0.9rem; }
.album-head__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.notice { margin: 0; color: var(--success); }
.delete { display: grid; gap: var(--space-3); }
.delete p { margin: 0; }
.delete__choice { display: grid; gap: var(--space-2); margin: 0; padding: 0; border: 0; }
.delete__option { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; }
.delete__option input { width: 24px; height: 24px; flex: none; }
.delete__error { color: var(--danger); }
</style>
