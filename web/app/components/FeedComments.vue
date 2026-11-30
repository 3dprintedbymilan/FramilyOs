<script setup lang="ts">
import type { PostComment } from '~/utils/feed'
import type { SpaceRole } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, postId: string, role: SpaceRole }>()
const emit = defineEmits<{ countChange: [delta: number] }>()

const { t, locale } = useI18n()
const { user } = useAuth()
const feedApi = useFeedApi(props.spaceId)
const list = usePagedList<PostComment>((cursor) => feedApi.listComments(props.postId, cursor), (comment) => comment.id)

const draft = ref('')
const sending = ref(false)
const error = ref('')
const editingId = ref<string | null>(null)
const editDraft = ref('')
const savingEdit = ref(false)
const pendingDelete = ref<PostComment | null>(null)
const confirmOpen = ref(false)
const deleting = ref(false)

onMounted(() => {
  void list.load()
})

function fail(caught: unknown) {
  error.value = t(`feed.errors.${feedErrorKey(toApiError(caught).status)}`)
}

const canSend = computed(() => draft.value.trim().length > 0 && draft.value.length <= maxCommentLength && !sending.value)

async function send() {
  if (!canSend.value) return
  sending.value = true
  error.value = ''
  try {
    const created = await feedApi.createComment(props.postId, draft.value.trim())
    list.append(created)
    emit('countChange', 1)
    draft.value = ''
  }
  catch (caught) {
    fail(caught)
  }
  finally {
    sending.value = false
  }
}

function startEdit(comment: PostComment) {
  editingId.value = comment.id
  editDraft.value = comment.text
  error.value = ''
  void nextTick(() => document.getElementById(`comment-edit-${comment.id}`)?.focus())
}

function stopEdit(comment: PostComment) {
  editingId.value = null
  void nextTick(() => document.getElementById(`comment-edit-btn-${comment.id}`)?.focus())
}

async function saveEdit(comment: PostComment) {
  const text = editDraft.value.trim()
  if (!text || text.length > maxCommentLength || savingEdit.value) return
  savingEdit.value = true
  error.value = ''
  try {
    list.replace(await feedApi.updateComment(comment.id, text))
    editingId.value = null
  }
  catch (caught) {
    fail(caught)
    if (toApiError(caught).status === 404) {
      list.remove(comment.id)
      emit('countChange', -1)
    }
  }
  finally {
    savingEdit.value = false
  }
}

function askDelete(comment: PostComment) {
  pendingDelete.value = comment
  confirmOpen.value = true
}

async function confirmDelete() {
  const comment = pendingDelete.value
  if (!comment || deleting.value) return
  deleting.value = true
  error.value = ''
  try {
    await feedApi.deleteComment(comment.id)
    list.remove(comment.id)
    emit('countChange', -1)
  }
  catch (caught) {
    fail(caught)
    if (toApiError(caught).status === 404) {
      list.remove(comment.id)
      emit('countChange', -1)
    }
  }
  finally {
    deleting.value = false
    confirmOpen.value = false
    pendingDelete.value = null
  }
}

async function react(comment: PostComment, emoji: string) {
  list.replace({ ...comment, reactions: toggleReaction(comment.reactions, emoji) })
  const adding = !reactionFor(comment.reactions, emoji).reactedByMe
  try {
    await feedApi.setReaction('comments', comment.id, emoji, adding)
  }
  catch (caught) {
    const current = list.items.value.find((item) => item.id === comment.id)
    if (current) list.replace({ ...current, reactions: toggleReaction(current.reactions, emoji) })
    fail(caught)
  }
}
</script>

<template>
  <section class="comments" :aria-label="t('feed.comments.label')" data-testid="comments">
    <LoadingState v-if="list.loading.value" />
    <ErrorState v-else-if="list.failed.value" :message="t('feed.comments.loadFailed')" @retry="list.load" />
    <template v-else>
      <p v-if="!list.items.value.length" class="comments__empty">{{ t('feed.comments.empty') }}</p>
      <ul v-else class="comments__list">
        <li v-for="comment in list.items.value" :key="comment.id" class="comment" data-testid="comment">
          <MemberAvatar :name="comment.author.displayName" />
          <div class="comment__main">
            <p class="comment__head">
              <strong>{{ comment.author.displayName }}</strong>
              <time :datetime="comment.createdAt">{{ relativeTime(comment.createdAt, new Date(), locale) }}</time>
              <span v-if="comment.editedAt" class="comment__edited">({{ t('feed.post.edited') }})</span>
            </p>
            <form v-if="editingId === comment.id" class="comment__edit" @submit.prevent="saveEdit(comment)">
              <textarea
                :id="`comment-edit-${comment.id}`"
                v-model="editDraft"
                class="field"
                rows="2"
                :maxlength="maxCommentLength"
                :aria-label="t('feed.comments.editLabel')"
              />
              <div class="row">
                <BaseButton type="submit" :loading="savingEdit" :disabled="!editDraft.trim()">{{ t('feed.comments.save') }}</BaseButton>
                <BaseButton variant="secondary" @click="stopEdit(comment)">{{ t('common.cancel') }}</BaseButton>
              </div>
            </form>
            <p v-else class="comment__text">{{ comment.text }}</p>
            <FeedReactionBar :reactions="comment.reactions" @toggle="react(comment, $event)" />
            <div v-if="editingId !== comment.id" class="row comment__actions">
              <button
                v-if="canEditContent(comment.author.userId, user?.id)"
                :id="`comment-edit-btn-${comment.id}`"
                type="button"
                class="link"
                @click="startEdit(comment)"
              >
                {{ t('feed.comments.edit') }}
              </button>
              <button
                v-if="canDeleteContent(comment.author.userId, user?.id, role)"
                type="button"
                class="link link--danger"
                @click="askDelete(comment)"
              >
                {{ t('feed.comments.delete') }}
              </button>
            </div>
          </div>
        </li>
      </ul>
      <div v-if="list.hasMore.value" class="comments__more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" @click="list.loadMore">{{ t('feed.comments.loadMore') }}</BaseButton>
        <p v-if="list.moreFailed.value" class="error" role="alert">{{ t('feed.comments.loadFailed') }}</p>
      </div>
    </template>

    <form class="comments__new" @submit.prevent="send">
      <label :for="`comment-new-${postId}`" class="visually-hidden">{{ t('feed.comments.newLabel') }}</label>
      <textarea
        :id="`comment-new-${postId}`"
        v-model="draft"
        class="field"
        rows="2"
        :maxlength="maxCommentLength"
        :placeholder="t('feed.comments.placeholder')"
      />
      <BaseButton type="submit" :loading="sending" :disabled="!canSend">{{ sending ? t('feed.comments.adding') : t('feed.comments.add') }}</BaseButton>
    </form>
    <p v-if="error" class="error" role="alert">{{ error }}</p>

    <BaseDialog v-model="confirmOpen" :title="t('feed.comments.deleteTitle')">
      <p>{{ t('feed.comments.deleteHint') }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="confirmOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="deleting" data-testid="confirm-delete-comment" @click="confirmDelete">{{ t('feed.comments.deleteConfirm') }}</BaseButton>
      </template>
    </BaseDialog>
  </section>
</template>

<style scoped>
.comments { display: grid; gap: var(--space-3); border-top: 1px solid var(--border); padding-top: var(--space-3); }
.comments__list { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); }
.comments__empty { margin: 0; color: var(--text-muted); }
.comment { display: flex; gap: var(--space-3); }
.comment__main { display: grid; gap: var(--space-2); min-width: 0; flex: 1; }
.comment__head { margin: 0; display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: baseline; }
.comment__head time, .comment__edited { color: var(--text-muted); font-size: 0.85rem; }
.comment__text { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
.comment__edit { display: grid; gap: var(--space-2); }
.comments__new { display: grid; gap: var(--space-2); }
.row { display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; }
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
.link { min-height: 44px; min-width: 44px; padding: 0 var(--space-1); background: none; border: 0; color: var(--accent); font: inherit; cursor: pointer; text-decoration: underline; }
.link--danger { color: var(--danger); }
.error { margin: 0; color: var(--danger); font-size: 0.9rem; }
.comments__more { display: grid; gap: var(--space-2); justify-items: start; }
</style>
