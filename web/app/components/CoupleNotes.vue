<script setup lang="ts">
import type { NoteFormState, NotesTab, PrivateNote } from '~/utils/couple'
import { buildNoteBody, coupleErrorKey, defaultNoteForm, isMineNote, issueKey, maxNoteBody, maxNoteTitle, needsShareConfirmation, noteToForm, notesForTab, noteVisibilities, validateNoteForm } from '~/utils/couple'

const props = defineProps<{ spaceId: string, archived: boolean }>()

const { t, locale } = useAuthorText()
const coupleApi = useCoupleApi(props.spaceId)
const route = useRoute()
const router = useRouter()

const notes = ref<PrivateNote[]>([])
const loading = ref(true)
const failed = ref(false)
const actionError = ref('')

const tab = computed<NotesTab>(() => (route.query.tab === 'shared' ? 'shared' : 'mine'))
const visible = computed(() => notesForTab(notes.value, tab.value))
const setTab = (next: NotesTab) => void router.replace({ query: next === 'shared' ? { tab: 'shared' } : {} })

async function load() {
  loading.value = true
  failed.value = false
  try {
    notes.value = await coupleApi.notes()
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}
onMounted(() => void load())

const editing = ref<PrivateNote | null>(null)
const adding = ref(false)
const formOpen = computed(() => adding.value || !!editing.value)
const form = reactive<NoteFormState>(defaultNoteForm())
const issues = ref<ReturnType<typeof validateNoteForm>>({})
const serverErrors = ref<Record<string, string>>({})
const failure = ref('')
const busy = ref(false)
const confirmOpen = ref(false)

function openForm(note: PrivateNote | null) {
  editing.value = note
  adding.value = !note
  Object.assign(form, note ? noteToForm(note) : defaultNoteForm())
  issues.value = {}
  serverErrors.value = {}
  failure.value = ''
  void nextTick(() => document.getElementById('note-body')?.focus())
}

function closeForm() {
  adding.value = false
  editing.value = null
  confirmOpen.value = false
}

const message = (field: keyof NoteFormState) => (issues.value[field] ? t(issueKey(issues.value[field]), { max: field === 'title' ? maxNoteTitle : maxNoteBody }) : serverErrors.value[field] ?? '')

function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  issues.value = validateNoteForm(form)
  const first = Object.keys(issues.value)[0]
  if (first) {
    void nextTick(() => document.getElementById(`note-${first}`)?.focus())
    return
  }
  if (needsShareConfirmation(editing.value?.visibility ?? null, form.visibility)) {
    confirmOpen.value = true
    return
  }
  void save()
}

async function save() {
  confirmOpen.value = false
  busy.value = true
  try {
    const body = buildNoteBody(form)
    const result = editing.value ? await coupleApi.updateNote(editing.value.id, body) : await coupleApi.createNote(body)
    const saved: PrivateNote = { ...result, isMine: result.isMine ?? true }
    notes.value = [saved, ...notes.value.filter((note) => note.id !== saved.id)]
    closeForm()
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = error.fields
    if (!Object.keys(error.fields).length) failure.value = t(coupleErrorKey(error, 'couple.notes.saveFailed'))
  }
  finally {
    busy.value = false
  }
}

const removing = ref<PrivateNote | null>(null)
const removeOpen = ref(false)
const removeBusy = ref(false)

function askRemove(note: PrivateNote) {
  removing.value = note
  removeOpen.value = true
}

async function confirmRemove() {
  const note = removing.value
  if (!note || removeBusy.value) return
  removeBusy.value = true
  actionError.value = ''
  try {
    await coupleApi.removeNote(note.id)
    notes.value = notes.value.filter((existing) => existing.id !== note.id)
  }
  catch (caught) {
    actionError.value = t(coupleErrorKey(toApiError(caught)))
  }
  finally {
    removeOpen.value = false
    removeBusy.value = false
  }
}

const stamp = (note: PrivateNote) => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }).format(new Date(note.updatedAt ?? note.createdAt))
</script>

<template>
  <div class="notes">
    <div class="chips" role="group" :aria-label="t('couple.notes.tabsLabel')">
      <button type="button" class="chip" :aria-pressed="tab === 'mine'" data-testid="tab-mine" @click="setTab('mine')">{{ t('couple.notes.tabMine') }}</button>
      <button type="button" class="chip" :aria-pressed="tab === 'shared'" data-testid="tab-shared" @click="setTab('shared')">{{ t('couple.notes.tabShared') }}</button>
    </div>

    <p v-if="tab === 'mine'" class="privacy" data-testid="privacy-note">
      <svg class="lock" viewBox="0 0 24 24" width="20" height="20" aria-hidden="true" focusable="false"><path d="M6 11h12v9H6zM8 11V8a4 4 0 018 0v3" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" /></svg>
      <span>{{ t('couple.notes.onlyYou') }}</span>
    </p>
    <p v-else class="privacy" data-testid="shared-note">{{ t('couple.notes.sharedExplain') }}</p>

    <div v-if="!archived && !formOpen" class="cactions">
      <BaseButton data-testid="add-note" @click="openForm(null)">{{ t('couple.notes.add') }}</BaseButton>
    </div>

    <BaseCard v-if="formOpen">
      <form class="cform" novalidate data-testid="note-form" @submit.prevent="submit" @keydown.esc="closeForm">
        <h3>{{ editing ? t('couple.notes.edit') : t('couple.notes.add') }}</h3>
        <CoupleField id="note-title" :label="t('couple.notes.fields.title')" :error="message('title')">
          <input id="note-title" v-model="form.title" class="cfield__input" type="text" :maxlength="maxNoteTitle" autocomplete="off" :aria-invalid="!!message('title')" :aria-describedby="message('title') ? 'note-title-error' : undefined" data-testid="note-title">
        </CoupleField>
        <CoupleField id="note-body" :label="t('couple.notes.fields.body')" :error="message('body')">
          <textarea id="note-body" v-model="form.body" class="cfield__input cfield__input--area" rows="6" :maxlength="maxNoteBody" :aria-invalid="!!message('body')" :aria-describedby="message('body') ? 'note-body-error' : undefined" data-testid="note-body" />
        </CoupleField>
        <fieldset class="visibility">
          <legend class="cfield__label">{{ t('couple.notes.fields.visibility') }}</legend>
          <label v-for="option in noteVisibilities" :key="option" class="cchoice">
            <input v-model="form.visibility" type="radio" name="note-visibility" :value="option" :data-testid="`visibility-${option}`">
            <span>{{ t(`couple.notes.visibility.${option}`) }}</span>
          </label>
          <p class="cfield__hint">{{ t(form.visibility === 'Mine' ? 'couple.notes.onlyYou' : 'couple.notes.sharedExplain') }}</p>
        </fieldset>
        <p v-if="failure" class="cfield__error" role="alert" data-testid="note-error">{{ failure }}</p>
        <div class="cactions">
          <BaseButton type="submit" :loading="busy" data-testid="note-submit">{{ t('common.save') }}</BaseButton>
          <BaseButton variant="secondary" @click="closeForm">{{ t('common.cancel') }}</BaseButton>
        </div>
      </form>
    </BaseCard>

    <p v-if="actionError" class="cfield__error" role="alert">{{ actionError }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('couple.loadFailed')" @retry="load" /></BaseCard>
    <BaseCard v-else-if="!visible.length" data-testid="notes-empty">
      <EmptyState :title="t(tab === 'mine' ? 'couple.notes.emptyMineTitle' : 'couple.notes.emptySharedTitle')" :hint="t(tab === 'mine' ? 'couple.notes.emptyMineHint' : 'couple.notes.emptySharedHint')" />
    </BaseCard>
    <ul v-else class="clist" data-testid="notes-list">
      <li v-for="note in visible" :key="note.id">
        <BaseCard class="note" data-testid="note">
          <h3 v-if="note.title" class="note__title">{{ note.title }}</h3>
          <p class="note__body">{{ note.body }}</p>
          <p class="note__meta">
            <StatusBadge :tone="note.visibility === 'Mine' ? 'neutral' : 'success'" data-testid="note-visibility">{{ note.visibility === 'Mine' ? t('couple.notes.badgeMine') : isMineNote(note) ? t('couple.notes.badgeSharedByYou') : t('couple.notes.badgeSharedByPartner') }}</StatusBadge>
            <span class="cmuted">{{ stamp(note) }}</span>
          </p>
          <div v-if="!archived && isMineNote(note)" class="cactions">
            <BaseButton variant="secondary" data-testid="edit-note" :aria-label="t('couple.notes.editNamed', { title: note.title || t('couple.notes.untitled') })" @click="openForm(note)">{{ t('common.edit') }}</BaseButton>
            <BaseButton variant="ghost" data-testid="delete-note" :aria-label="t('couple.notes.deleteNamed', { title: note.title || t('couple.notes.untitled') })" @click="askRemove(note)">{{ t('common.delete') }}</BaseButton>
          </div>
        </BaseCard>
      </li>
    </ul>

    <BaseDialog v-model="confirmOpen" :title="t('couple.notes.shareTitle')">
      <p>{{ t('couple.notes.shareBody') }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="share-cancel" @click="confirmOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="busy" data-testid="share-confirm" @click="save">{{ t('couple.notes.shareConfirm') }}</BaseButton>
      </template>
    </BaseDialog>

    <BaseDialog v-model="removeOpen" :title="t('couple.notes.deleteTitle')">
      <p>{{ t('couple.notes.deleteBody') }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="removeOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="removeBusy" data-testid="confirm-delete-note" @click="confirmRemove">{{ t('common.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.notes { display: grid; gap: var(--space-4); }
h3 { margin: 0; font-size: 1.05rem; }
.chips { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.chip { min-height: 44px; padding: 0 var(--space-4); border-radius: 999px; border: 1px solid var(--border); background: var(--surface); color: var(--text); font: inherit; cursor: pointer; }
.chip[aria-pressed='true'] { background: var(--accent); color: var(--accent-contrast); border-color: var(--accent); font-weight: 700; }
.privacy { display: flex; align-items: center; gap: var(--space-2); margin: 0; padding: var(--space-3) var(--space-4); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface-2); font-weight: 600; }
.lock { flex: none; }
.visibility { border: 0; margin: 0; padding: 0; min-width: 0; display: grid; gap: var(--space-1); }
.note { display: grid; gap: var(--space-2); }
.note__title { overflow-wrap: anywhere; }
.note__body { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
.note__meta { margin: 0; display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; }
</style>
