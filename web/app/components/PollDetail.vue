<script setup lang="ts">
import type { Poll, PollFormState } from '~/utils/polls'

const props = defineProps<{ spaceId: string, pollId: string }>()

const router = useRouter()
const { t, locale, who, me } = useAuthorText()
const pollsApi = usePollsApi(props.spaceId)
const zone = localTimeZone()

const poll = ref<Poll | null>(null)
const loading = ref(true)
const notFound = ref(false)
const failed = ref(false)
const actionError = ref('')
const announcement = ref('')
const busyAction = ref(false)

const rows = computed(() => (poll.value ? resultRows(poll.value) : []))
const tied = computed(() => rows.value.filter((row) => row.winner).length > 1)
const label = (option: Poll['options'][number]) => optionLabel(option, locale.value)

async function load(quiet = false) {
  if (!quiet) loading.value = true
  notFound.value = false
  failed.value = false
  try {
    poll.value = await pollsApi.get(props.pollId)
  }
  catch (caught) {
    const status = toApiError(caught).status
    if (status === 404 || status === 403) notFound.value = true
    else if (!quiet) failed.value = true
  }
  finally {
    loading.value = false
  }
}

onMounted(() => {
  void load()
})

/* ---------- voting ---------- */

let sequence = 0

function summary(source: Poll): string {
  return resultRows(source)
    .map((row) => t('polls.announce.row', { option: label(row.option), votes: t('polls.votes', row.option.voteCount), percent: formatShare(row.percent, locale.value) }))
    .join('; ')
}

async function select(next: string[]) {
  const previous = poll.value
  if (!previous || previous.isClosed) return
  const token = ++sequence
  actionError.value = ''
  const optimistic = applyVote(previous, next, me.value)
  poll.value = optimistic
  announcement.value = t(next.length ? 'polls.announce.voted' : 'polls.announce.cleared', { summary: summary(optimistic) })
  try {
    const fresh = next.length ? await pollsApi.vote(props.pollId, next) : await pollsApi.clearVote(props.pollId)
    if (token === sequence) {
      poll.value = fresh
      announcement.value = t(next.length ? 'polls.announce.voted' : 'polls.announce.cleared', { summary: summary(fresh) })
    }
  }
  catch (caught) {
    const error = toApiError(caught)
    if (token === sequence) {
      poll.value = previous
      announcement.value = t('polls.announce.failed')
    }
    actionError.value = t(pollErrorKey(error, 'polls.errors.voteFailed'))
    if (error.code === 'poll_closed' || error.code === 'invalid_option') await load(true)
  }
}

function onPick(optionId: string, event: Event) {
  const current = poll.value
  if (!current) return
  const checked = (event.target as HTMLInputElement).checked
  void select(nextSelection(current.kind, current.myOptionIds, optionId, checked))
}

/* ---------- options ---------- */

const newOption = ref('')
const addError = ref('')
const adding = ref(false)

const addLabel = computed(() => (poll.value?.optionType === 'Date' ? t('polls.addOption.labelDate') : t('polls.addOption.labelText')))

function addInputError(current: Poll): string {
  const value = newOption.value.trim()
  if (!value) return current.optionType === 'Date' ? t('polls.form.validation.dateRequired') : t('polls.form.validation.optionRequired')
  if (current.optionType === 'Text') {
    if (value.length > maxPollOptionText) return t('polls.form.validation.optionTooLong')
    if (current.options.some((option) => normalizeOptionText(option.text ?? '') === normalizeOptionText(value))) return t('polls.form.validation.optionDuplicate')
    return ''
  }
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return t('polls.form.validation.dateInvalid')
  if (current.options.some((option) => option.date === value)) return t('polls.form.validation.dateDuplicate')
  if (value < '2000-01-01' || value < addDays(todayKey(new Date(), zone), -1)) return t('polls.form.validation.datePast')
  return ''
}

async function addOption() {
  const current = poll.value
  if (!current || adding.value) return
  addError.value = addInputError(current)
  if (addError.value) return
  adding.value = true
  actionError.value = ''
  try {
    const value = newOption.value.trim()
    poll.value = await pollsApi.addOption(props.pollId, current.optionType === 'Date' ? { date: value } : { text: value })
    newOption.value = ''
  }
  catch (caught) {
    const error = toApiError(caught)
    const field = Object.values(error.fields)[0]
    addError.value = field || t(pollErrorKey(error, 'polls.errors.addFailed'))
    if (error.code === 'poll_closed') await load(true)
  }
  finally {
    adding.value = false
  }
}

async function removeOption(option: Poll['options'][number]) {
  if (!poll.value || busyAction.value) return
  busyAction.value = true
  actionError.value = ''
  try {
    poll.value = await pollsApi.removeOption(props.pollId, option.id)
  }
  catch (caught) {
    const error = toApiError(caught)
    actionError.value = t(pollErrorKey(error, 'polls.errors.removeFailed'))
    if (error.code === 'option_has_votes' || error.code === 'min_options') await load(true)
  }
  finally {
    busyAction.value = false
  }
}

/* ---------- manager actions ---------- */

type Confirm = 'close' | 'reopen' | 'delete'
const confirmKind = ref<Confirm | null>(null)
const confirmOpen = computed({
  get: () => confirmKind.value !== null,
  set: (value: boolean) => {
    if (!value) confirmKind.value = null
  },
})
const confirmError = ref('')

function ask(kind: Confirm) {
  confirmError.value = ''
  confirmKind.value = kind
}

async function confirmAction() {
  const kind = confirmKind.value
  if (!kind || busyAction.value) return
  busyAction.value = true
  confirmError.value = ''
  try {
    if (kind === 'delete') {
      await pollsApi.remove(props.pollId)
      confirmKind.value = null
      await router.push(`/spaces/${props.spaceId}/polls`)
      return
    }
    poll.value = kind === 'close' ? await pollsApi.close(props.pollId) : await pollsApi.reopen(props.pollId)
    confirmKind.value = null
  }
  catch (caught) {
    const error = toApiError(caught)
    if (error.status === 404 && kind === 'delete') await router.push(`/spaces/${props.spaceId}/polls`)
    else confirmError.value = t(pollErrorKey(error, 'polls.errors.actionFailed'))
  }
  finally {
    busyAction.value = false
  }
}

/* ---------- edit ---------- */

const editOpen = ref(false)
const edit = reactive<Pick<PollFormState, 'question' | 'description' | 'closesAt' | 'allowAddOptions'>>({ question: '', description: '', closesAt: '', allowAddOptions: false })
const editErrors = reactive<{ question: string, description: string, closesAt: string, general: string }>({ question: '', description: '', closesAt: '', general: '' })
const editBusy = ref(false)

function openEdit() {
  const current = poll.value
  if (!current) return
  Object.assign(edit, { question: current.question, description: current.description ?? '', closesAt: closesAtToWall(current.closesAt, zone), allowAddOptions: current.allowAddOptions })
  Object.assign(editErrors, { question: '', description: '', closesAt: '', general: '' })
  editOpen.value = true
}

async function saveEdit() {
  if (editBusy.value) return
  const checked = validatePollForm({ ...defaultPollForm(), ...edit, options: ['a', 'b'] }, new Date(), zone)
  // an unchanged past closing time is fine to keep; only a newly typed one has to be in the future
  const keptClosesAt = poll.value?.closesAt && closesAtToWall(poll.value.closesAt, zone) === edit.closesAt
  Object.assign(editErrors, {
    question: checked.question ? t(checked.question) : '',
    description: checked.description ? t(checked.description) : '',
    closesAt: checked.closesAt && !keptClosesAt ? t(checked.closesAt) : '',
    general: '',
  })
  if (editErrors.question || editErrors.description || editErrors.closesAt) return
  editBusy.value = true
  try {
    poll.value = await pollsApi.update(props.pollId, buildPollEditBody(edit, zone))
    editOpen.value = false
  }
  catch (caught) {
    const error = toApiError(caught)
    for (const [field, message] of Object.entries(error.fields)) {
      const slot = serverFieldToSlot(field)
      if (slot === 'question' || slot === 'description' || slot === 'closesAt') editErrors[slot] = message
    }
    if (!editErrors.question && !editErrors.description && !editErrors.closesAt) editErrors.general = t(pollErrorKey(error, 'polls.errors.actionFailed'))
  }
  finally {
    editBusy.value = false
  }
}

const confirmTitle = computed(() => (confirmKind.value ? t(`polls.confirm.${confirmKind.value}Title`) : ''))
const confirmHint = computed(() => (confirmKind.value ? t(`polls.confirm.${confirmKind.value}Hint`) : ''))
</script>

<template>
  <div class="detail">
    <NuxtLink :to="`/spaces/${spaceId}/polls`" class="tap-link">{{ t('polls.backToList') }}</NuxtLink>
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="poll-not-found">
      <EmptyState :title="t('polls.notFoundTitle')" :hint="t('polls.notFoundHint')" />
    </BaseCard>
    <BaseCard v-else-if="failed || !poll"><ErrorState @retry="load()" /></BaseCard>
    <template v-else>
      <BaseCard data-testid="poll-detail">
        <div class="head">
          <div class="head__main">
            <h2 data-testid="poll-question">{{ poll.question }}</h2>
            <PollMeta :poll="poll" />
            <p v-if="poll.description" class="description" data-testid="poll-description">{{ poll.description }}</p>
          </div>
          <div v-if="poll.canManage" class="head__actions" data-testid="manager-actions">
            <BaseButton variant="secondary" data-testid="edit-poll" @click="openEdit">{{ t('polls.manage.edit') }}</BaseButton>
            <BaseButton v-if="!poll.isClosed" variant="secondary" data-testid="close-poll" @click="ask('close')">{{ t('polls.manage.close') }}</BaseButton>
            <BaseButton v-else variant="secondary" data-testid="reopen-poll" @click="ask('reopen')">{{ t('polls.manage.reopen') }}</BaseButton>
            <BaseButton variant="secondary" data-testid="delete-poll" @click="ask('delete')">{{ t('polls.manage.delete') }}</BaseButton>
          </div>
        </div>

        <p v-if="poll.isClosed" class="note" data-testid="poll-closed-note">{{ t('polls.closedReadOnly') }}</p>
        <p v-if="poll.anonymous" class="note" data-testid="poll-anonymous-note">{{ t('polls.anonymousNote') }}</p>

        <component :is="poll.isClosed ? 'section' : 'fieldset'" class="choices" :aria-label="poll.isClosed ? t('polls.finalResults') : undefined" data-testid="poll-options">
          <legend v-if="!poll.isClosed" class="choices__legend">{{ t(`polls.legend.${poll.kind}`) }}</legend>
          <ul class="rows">
            <li v-for="row in rows" :key="row.option.id" class="row" :data-testid="`row-${row.option.id}`">
              <PollResultRow :row="row" :label="label(row.option)" :tied="tied" :row-id="`opt-${row.option.id}`">
                <template v-if="!poll.isClosed" #control="{ inputId, describedBy }">
                  <span class="pick">
                    <input
                      :id="inputId"
                      class="pick__box"
                      :type="poll.kind === 'Single' ? 'radio' : 'checkbox'"
                      :name="`vote-${poll.id}`"
                      :checked="row.mine"
                      :aria-describedby="describedBy"
                      :data-testid="`vote-${row.option.id}`"
                      @change="onPick(row.option.id, $event)"
                    >
                    <label :for="inputId" class="pick__label" data-testid="option-label">{{ label(row.option) }}</label>
                  </span>
                </template>
              </PollResultRow>
              <details v-if="!poll.anonymous && row.option.voteCount > 0" class="voters" :data-testid="`voters-${row.option.id}`">
                <summary class="voters__summary">{{ t('polls.showVoters', row.option.voteCount) }}</summary>
                <ul class="voters__list">
                  <li v-for="(voter, index) in row.option.voters" :key="voter.userId ?? `former-${index}`" class="voter" data-testid="voter">
                    <MemberAvatar :name="who(voter)" />
                    <span>{{ who(voter) }}</span>
                  </li>
                </ul>
                <p v-if="row.option.voters.length < row.option.voteCount" class="voters__more">{{ t('polls.moreVoters', row.option.voteCount - row.option.voters.length) }}</p>
              </details>
              <BaseButton
                v-if="canRemoveOption(poll, row.option)"
                variant="ghost"
                class="row__remove"
                :disabled="busyAction"
                :aria-label="t('polls.removeOptionNamed', { name: label(row.option) })"
                :data-testid="`remove-${row.option.id}`"
                @click="removeOption(row.option)"
              >
                {{ t('polls.removeOption') }}
              </BaseButton>
            </li>
          </ul>
        </component>

        <div v-if="!poll.isClosed && poll.myOptionIds.length" class="clear">
          <BaseButton variant="secondary" data-testid="clear-vote" @click="select([])">{{ t('polls.clearVote') }}</BaseButton>
        </div>

        <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
        <p v-if="actionError" class="error" role="alert" data-testid="poll-error">{{ actionError }}</p>
      </BaseCard>

      <BaseCard v-if="canAddOption(poll)" data-testid="add-option-card">
        <form class="add" novalidate @submit.prevent="addOption">
          <div class="field">
            <label for="add-option-input" class="field__label">{{ addLabel }}</label>
            <input
              id="add-option-input"
              v-model="newOption"
              class="field__input"
              :type="poll.optionType === 'Date' ? 'date' : 'text'"
              :maxlength="poll.optionType === 'Date' ? undefined : 100"
              autocomplete="off"
              :aria-invalid="!!addError"
              :aria-describedby="addError ? 'add-option-error' : undefined"
              data-testid="add-option-input"
            >
            <p v-if="addError" id="add-option-error" class="field__error" role="alert" data-testid="add-option-error">{{ addError }}</p>
          </div>
          <BaseButton type="submit" variant="secondary" :loading="adding" data-testid="add-option-submit">{{ t('polls.addOption.submit') }}</BaseButton>
        </form>
      </BaseCard>
      <p v-else-if="!poll.isClosed && poll.options.length >= maxPollOptions && (poll.allowAddOptions || poll.canManage)" class="note" data-testid="max-options-note">{{ t('polls.addOption.maxReached', { max: maxPollOptions }) }}</p>

      <BaseDialog v-model="confirmOpen" :title="confirmTitle">
        <p>{{ confirmHint }}</p>
        <p v-if="confirmError" class="error" role="alert" data-testid="confirm-error">{{ confirmError }}</p>
        <template #actions>
          <BaseButton variant="secondary" data-testid="cancel-confirm" @click="confirmKind = null">{{ t('common.cancel') }}</BaseButton>
          <BaseButton :loading="busyAction" data-testid="confirm-action" @click="confirmAction">{{ confirmKind ? t(`polls.confirm.${confirmKind}Action`) : '' }}</BaseButton>
        </template>
      </BaseDialog>

      <BaseDialog v-model="editOpen" :title="t('polls.form.editTitle')">
        <form id="poll-edit-form" class="edit" novalidate data-testid="poll-edit-form" @submit.prevent="saveEdit">
          <div class="field">
            <label for="edit-question" class="field__label">{{ t('polls.form.question') }}</label>
            <input id="edit-question" v-model="edit.question" class="field__input" type="text" maxlength="200" :aria-invalid="!!editErrors.question" :aria-describedby="editErrors.question ? 'edit-question-error' : undefined">
            <p v-if="editErrors.question" id="edit-question-error" class="field__error" role="alert" data-testid="edit-error-question">{{ editErrors.question }}</p>
          </div>
          <div class="field">
            <label for="edit-description" class="field__label">{{ t('polls.form.description') }}</label>
            <textarea id="edit-description" v-model="edit.description" class="field__input field__input--area" rows="3" maxlength="500" :aria-invalid="!!editErrors.description" :aria-describedby="editErrors.description ? 'edit-description-error' : undefined" />
            <p v-if="editErrors.description" id="edit-description-error" class="field__error" role="alert">{{ editErrors.description }}</p>
          </div>
          <div class="field">
            <label for="edit-closes-at" class="field__label">{{ t('polls.form.closesAt') }}</label>
            <input id="edit-closes-at" v-model="edit.closesAt" class="field__input" type="datetime-local" :aria-invalid="!!editErrors.closesAt" :aria-describedby="editErrors.closesAt ? 'edit-closes-at-error' : undefined">
            <p v-if="editErrors.closesAt" id="edit-closes-at-error" class="field__error" role="alert">{{ editErrors.closesAt }}</p>
          </div>
          <label class="check">
            <input v-model="edit.allowAddOptions" type="checkbox" class="check__box" data-testid="edit-allow-add">
            <span>{{ t('polls.form.allowAddOptions') }}</span>
          </label>
          <p v-if="editErrors.general" class="error" role="alert">{{ editErrors.general }}</p>
        </form>
        <template #actions>
          <BaseButton variant="secondary" @click="editOpen = false">{{ t('common.cancel') }}</BaseButton>
          <BaseButton type="submit" form="poll-edit-form" :loading="editBusy" data-testid="save-edit">{{ t('polls.form.save') }}</BaseButton>
        </template>
      </BaseDialog>
    </template>
  </div>
</template>

<style scoped>
.detail { display: grid; gap: var(--space-4); }
.head { display: flex; flex-wrap: wrap; justify-content: space-between; gap: var(--space-4); }
.head__main { min-width: 0; flex: 1 1 16rem; display: grid; gap: var(--space-2); }
.head h2 { margin: 0; overflow-wrap: anywhere; }
.description { margin: 0; color: var(--text-muted); overflow-wrap: anywhere; white-space: pre-line; }
.head__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: flex-start; }
.note { margin: var(--space-3) 0 0; color: var(--text-muted); font-size: 0.9rem; }
.choices { border: 0; margin: var(--space-4) 0 0; padding: 0; min-width: 0; }
.choices__legend { padding: 0; font-weight: 700; margin-bottom: var(--space-3); }
.rows { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); }
.row { display: grid; gap: var(--space-1); min-width: 0; }
.row__remove { justify-self: start; }
.pick { display: flex; align-items: center; gap: var(--space-3); flex: 1 1 auto; min-width: 0; }
.pick__box { width: 24px; height: 24px; margin: 0; accent-color: var(--accent); flex: none; }
.pick__label { flex: 1 1 auto; min-width: 0; min-height: 44px; display: inline-flex; align-items: center; font-weight: 600; overflow-wrap: anywhere; cursor: pointer; }
.voters__summary { display: inline-flex; align-items: center; min-height: 44px; color: var(--accent); cursor: pointer; font-size: 0.9rem; }
.voters__list { list-style: none; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: var(--space-2) var(--space-4); }
.voter { display: inline-flex; align-items: center; gap: var(--space-2); }
.voters__more { margin: var(--space-1) 0 0; color: var(--text-muted); font-size: 0.85rem; }
.clear { margin-top: var(--space-3); }
.error { margin: var(--space-3) 0 0; color: var(--danger); }
.add { display: flex; flex-wrap: wrap; align-items: flex-end; gap: var(--space-3); }
.add .field { flex: 1 1 14rem; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; min-width: 0; width: 100%; }
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.edit { display: grid; gap: var(--space-3); width: 400px; max-width: 100%; }
.check { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; cursor: pointer; }
.check__box { width: 24px; height: 24px; accent-color: var(--accent); flex: none; margin: 0; }
</style>
