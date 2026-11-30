<script setup lang="ts">
import type { Post } from '~/utils/feed'
import type { SpaceRole } from '~/utils/spaces'

const props = defineProps<{ post: Post, role: SpaceRole }>()
const emit = defineEmits<{ update: [post: Post], removed: [id: string] }>()

const { t, locale } = useI18n()
const { user } = useAuth()
const feedApi = useFeedApi(props.post.spaceId)

const error = ref('')
const editing = ref(false)
const editDraft = ref('')
const saving = ref(false)
const confirmOpen = ref(false)
const deleting = ref(false)
const showComments = ref(false)
const lightboxIndex = ref<number | null>(null)

const mine = computed(() => canEditContent(props.post.author.userId, user.value?.id))
const mayDelete = computed(() => canDeleteContent(props.post.author.userId, user.value?.id, props.role))
const canSave = computed(() => {
  const text = editDraft.value.trim()
  return (text.length > 0 || props.post.images.length > 0) && text.length <= maxPostLength && !saving.value
})

function fail(caught: unknown) {
  const status = toApiError(caught).status
  error.value = t(`feed.errors.${feedErrorKey(status)}`)
  if (status === 404) emit('removed', props.post.id)
}

function startEdit() {
  editDraft.value = props.post.text
  editing.value = true
  error.value = ''
  void nextTick(() => document.getElementById(`post-edit-${props.post.id}`)?.focus())
}

function stopEdit() {
  editing.value = false
  void nextTick(() => document.getElementById(`post-edit-btn-${props.post.id}`)?.focus())
}

async function save() {
  if (!canSave.value) return
  saving.value = true
  error.value = ''
  try {
    emit('update', await feedApi.updatePost(props.post.id, editDraft.value.trim()))
    editing.value = false
    void nextTick(() => document.getElementById(`post-edit-btn-${props.post.id}`)?.focus())
  }
  catch (caught) {
    fail(caught)
  }
  finally {
    saving.value = false
  }
}

async function confirmDelete() {
  if (deleting.value) return
  deleting.value = true
  error.value = ''
  try {
    await feedApi.deletePost(props.post.id)
    emit('removed', props.post.id)
  }
  catch (caught) {
    fail(caught)
  }
  finally {
    deleting.value = false
    confirmOpen.value = false
  }
}

async function react(emoji: string) {
  const adding = !reactionFor(props.post.reactions, emoji).reactedByMe
  emit('update', { ...props.post, reactions: toggleReaction(props.post.reactions, emoji) })
  error.value = ''
  try {
    await feedApi.setReaction('posts', props.post.id, emoji, adding)
  }
  catch (caught) {
    emit('update', { ...props.post, reactions: toggleReaction(props.post.reactions, emoji) })
    fail(caught)
  }
}

function onCountChange(delta: number) {
  emit('update', { ...props.post, commentCount: Math.max(0, props.post.commentCount + delta) })
}
</script>

<template>
  <article class="post" data-testid="post" :aria-label="t('feed.post.by', { name: post.author.displayName })">
    <header class="post__head">
      <MemberAvatar :name="post.author.displayName" />
      <div class="post__who">
        <strong>{{ post.author.displayName }}</strong>
        <span class="post__time">
          <time :datetime="post.createdAt">{{ relativeTime(post.createdAt, new Date(), locale) }}</time>
          <span v-if="post.editedAt" data-testid="edited-marker">({{ t('feed.post.edited') }})</span>
        </span>
      </div>
      <div v-if="!editing && (mine || mayDelete)" class="post__actions" role="group" :aria-label="t('feed.post.actions')">
        <button v-if="mine" :id="`post-edit-btn-${post.id}`" type="button" class="link" @click="startEdit">{{ t('feed.post.edit') }}</button>
        <button v-if="mayDelete" type="button" class="link link--danger" @click="confirmOpen = true">{{ t('feed.post.delete') }}</button>
      </div>
    </header>

    <form v-if="editing" class="post__edit" @submit.prevent="save">
      <textarea
        :id="`post-edit-${post.id}`"
        v-model="editDraft"
        class="field"
        rows="4"
        :maxlength="maxPostLength"
        :aria-label="t('feed.post.editLabel')"
      />
      <div class="row">
        <BaseButton type="submit" :loading="saving" :disabled="!canSave">{{ saving ? t('feed.post.saving') : t('feed.post.save') }}</BaseButton>
        <BaseButton variant="secondary" @click="stopEdit">{{ t('common.cancel') }}</BaseButton>
      </div>
    </form>
    <p v-else-if="post.text" class="post__text" data-testid="post-text">{{ post.text }}</p>

    <FeedImageGrid :images="post.images" :author-name="post.author.displayName" @open="lightboxIndex = $event" />
    <FeedLightbox v-model="lightboxIndex" :images="post.images" :alt="t('feed.post.imageAlt', { n: (lightboxIndex ?? 0) + 1, total: post.images.length, name: post.author.displayName })" />

    <FeedReactionBar :reactions="post.reactions" @toggle="react" />

    <button
      type="button"
      class="link post__comments-toggle"
      :aria-expanded="showComments"
      :aria-controls="`comments-${post.id}`"
      data-testid="comments-toggle"
      @click="showComments = !showComments"
    >
      {{ t('feed.comments.toggle', post.commentCount) }}
    </button>
    <div :id="`comments-${post.id}`">
      <FeedComments v-if="showComments" :space-id="post.spaceId" :post-id="post.id" :role="role" @count-change="onCountChange" />
    </div>

    <p v-if="error" class="error" role="alert">{{ error }}</p>

    <BaseDialog v-model="confirmOpen" :title="t('feed.post.deleteTitle')">
      <p>{{ t('feed.post.deleteHint') }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="confirmOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="deleting" data-testid="confirm-delete-post" @click="confirmDelete">{{ t('feed.post.deleteConfirm') }}</BaseButton>
      </template>
    </BaseDialog>
  </article>
</template>

<style scoped>
.post {
  display: grid;
  gap: var(--space-3);
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  padding: var(--space-4);
  box-shadow: var(--shadow);
}
.post__head { display: flex; align-items: center; gap: var(--space-3); }
.post__who { display: grid; min-width: 0; flex: 1; }
.post__who strong { overflow-wrap: anywhere; }
.post__time { color: var(--text-muted); font-size: 0.85rem; display: flex; gap: var(--space-1); }
.post__actions { display: flex; gap: var(--space-1); }
.post__text { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
.post__edit { display: grid; gap: var(--space-2); }
.row { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.field {
  width: 100%;
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  resize: vertical;
}
.link { min-height: 44px; min-width: 44px; padding: 0 var(--space-2); background: none; border: 0; color: var(--accent); font: inherit; cursor: pointer; text-decoration: underline; }
.link--danger { color: var(--danger); }
.post__comments-toggle { justify-self: start; padding-left: 0; }
.error { margin: 0; color: var(--danger); font-size: 0.9rem; }
@media (pointer: coarse) {
  .link { min-height: 44px; }
}
</style>
