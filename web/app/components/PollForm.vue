<script setup lang="ts">
import type { Poll, PollFormErrors, PollFormState, PollKind, PollOptionType } from '~/utils/polls'

const props = defineProps<{ spaceId: string }>()
const emit = defineEmits<{ saved: [poll: Poll] }>()

const { t } = useI18n()
const pollsApi = usePollsApi(props.spaceId)
const zone = localTimeZone()

const form = reactive<PollFormState>(defaultPollForm())
const errors = ref<PollFormErrors>({})
const serverErrors = ref<Partial<Record<'question' | 'description' | 'closesAt' | 'options', string>>>({})
const failure = ref('')
const busy = ref(false)

const errorText = (key: string | undefined) => (key ? t(key) : '')
const questionError = computed(() => errorText(errors.value.question) || serverErrors.value.question || '')
const descriptionError = computed(() => errorText(errors.value.description) || serverErrors.value.description || '')
const closesAtError = computed(() => errorText(errors.value.closesAt) || serverErrors.value.closesAt || '')
const optionsError = computed(() => errorText(errors.value.options) || serverErrors.value.options || '')
const optionError = (index: number) => errorText(errors.value.option?.[index])

function setKind(kind: PollKind) {
  form.kind = kind
}

function setType(type: PollOptionType) {
  if (form.optionType === type) return
  form.optionType = type
  form.options = form.options.map(() => '')
  errors.value = {}
}

function addOption() {
  if (form.options.length >= maxPollOptions) return
  form.options.push('')
  void nextTick(() => document.getElementById(`poll-option-${form.options.length - 1}`)?.focus())
}

function removeOption(index: number) {
  if (form.options.length <= minPollOptions) return
  form.options.splice(index, 1)
  void nextTick(() => document.getElementById(`poll-option-${Math.min(index, form.options.length - 1)}`)?.focus())
}

function focusFirstError() {
  void nextTick(() => {
    const e = errors.value
    const firstOption = e.option ? Math.min(...Object.keys(e.option).map(Number)) : -1
    const target = e.question ? 'poll-question' : e.description ? 'poll-description' : firstOption >= 0 ? `poll-option-${firstOption}` : e.options ? 'poll-add-option' : e.closesAt ? 'poll-closes-at' : null
    if (target) document.getElementById(target)?.focus()
  })
}

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  errors.value = validatePollForm(form, new Date(), zone)
  if (hasPollErrors(errors.value)) {
    focusFirstError()
    return
  }
  busy.value = true
  try {
    emit('saved', await pollsApi.create(buildPollBody(form, zone)))
  }
  catch (caught) {
    const error = toApiError(caught)
    const mapped: typeof serverErrors.value = {}
    for (const [field, message] of Object.entries(error.fields)) {
      const slot = serverFieldToSlot(field)
      if (slot && !mapped[slot]) mapped[slot] = message
    }
    serverErrors.value = mapped
    if (!Object.keys(mapped).length) failure.value = t(pollErrorKey(error, 'polls.form.saveFailed'))
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <BaseCard>
    <form class="form" novalidate data-testid="poll-form" @submit.prevent="submit">
      <div class="field">
        <label for="poll-question" class="field__label">{{ t('polls.form.question') }}</label>
        <input id="poll-question" v-model="form.question" class="field__input" type="text" maxlength="200" autocomplete="off" :aria-invalid="!!questionError" :aria-describedby="questionError ? 'poll-question-error' : undefined">
        <p v-if="questionError" id="poll-question-error" class="field__error" role="alert" data-testid="error-question">{{ questionError }}</p>
      </div>

      <div class="field">
        <label for="poll-description" class="field__label">{{ t('polls.form.description') }}</label>
        <textarea id="poll-description" v-model="form.description" class="field__input field__input--area" rows="3" maxlength="500" :aria-invalid="!!descriptionError" :aria-describedby="descriptionError ? 'poll-description-error' : undefined" />
        <p v-if="descriptionError" id="poll-description-error" class="field__error" role="alert">{{ descriptionError }}</p>
      </div>

      <fieldset class="group">
        <legend class="field__label">{{ t('polls.form.kindLegend') }}</legend>
        <label v-for="kind in pollKinds" :key="kind" class="choice">
          <input type="radio" name="poll-kind" class="choice__box" :value="kind" :checked="form.kind === kind" :data-testid="`kind-${kind}`" @change="setKind(kind)">
          <span><strong>{{ t(`polls.kinds.${kind}`) }}</strong><span class="choice__hint">{{ t(`polls.kindHints.${kind}`) }}</span></span>
        </label>
      </fieldset>

      <fieldset class="group">
        <legend class="field__label">{{ t('polls.form.typeLegend') }}</legend>
        <label v-for="type in pollOptionTypes" :key="type" class="choice">
          <input type="radio" name="poll-type" class="choice__box" :value="type" :checked="form.optionType === type" :data-testid="`type-${type}`" @change="setType(type)">
          <span><strong>{{ t(`polls.optionTypes.${type}`) }}</strong><span class="choice__hint">{{ t(`polls.optionTypeHints.${type}`) }}</span></span>
        </label>
      </fieldset>

      <fieldset class="group" :aria-describedby="optionsError ? 'poll-options-error' : undefined">
        <legend class="field__label">{{ t('polls.form.optionsLegend', { min: minPollOptions, max: maxPollOptions }) }}</legend>
        <ul class="options">
          <li v-for="(_, index) in form.options" :key="index" class="option">
            <div class="field option__field">
              <label :for="`poll-option-${index}`" class="field__label">{{ form.optionType === 'Text' ? t('polls.form.optionN', { n: index + 1 }) : t('polls.form.dateN', { n: index + 1 }) }}</label>
              <input
                :id="`poll-option-${index}`"
                v-model="form.options[index]"
                class="field__input"
                :type="form.optionType === 'Text' ? 'text' : 'date'"
                :maxlength="form.optionType === 'Text' ? 100 : undefined"
                autocomplete="off"
                :aria-invalid="!!optionError(index)"
                :aria-describedby="optionError(index) ? `poll-option-${index}-error` : undefined"
                :data-testid="`option-input-${index}`"
              >
              <p v-if="optionError(index)" :id="`poll-option-${index}-error`" class="field__error" role="alert">{{ optionError(index) }}</p>
            </div>
            <BaseButton v-if="form.options.length > minPollOptions" variant="secondary" class="option__remove" :aria-label="t('polls.form.removeOptionN', { n: index + 1 })" :data-testid="`remove-option-${index}`" @click="removeOption(index)">
              {{ t('polls.form.removeOption') }}
            </BaseButton>
          </li>
        </ul>
        <p v-if="optionsError" id="poll-options-error" class="field__error" role="alert" data-testid="error-options">{{ optionsError }}</p>
        <div>
          <BaseButton id="poll-add-option" variant="secondary" :disabled="form.options.length >= maxPollOptions" data-testid="add-option-row" @click="addOption">
            {{ form.optionType === 'Text' ? t('polls.form.addOptionRow') : t('polls.form.addDateRow') }}
          </BaseButton>
          <p v-if="form.options.length >= maxPollOptions" class="field__hint">{{ t('polls.form.maxReached', { max: maxPollOptions }) }}</p>
        </div>
      </fieldset>

      <div class="field">
        <label for="poll-closes-at" class="field__label">{{ t('polls.form.closesAt') }}</label>
        <input id="poll-closes-at" v-model="form.closesAt" class="field__input" type="datetime-local" :aria-invalid="!!closesAtError" :aria-describedby="`poll-closes-at-hint${closesAtError ? ' poll-closes-at-error' : ''}`">
        <p id="poll-closes-at-hint" class="field__hint">{{ t('polls.form.closesAtHint', { zone }) }}</p>
        <p v-if="closesAtError" id="poll-closes-at-error" class="field__error" role="alert" data-testid="error-closes-at">{{ closesAtError }}</p>
      </div>

      <label class="choice">
        <input v-model="form.allowAddOptions" type="checkbox" class="choice__box" data-testid="allow-add-options">
        <span><strong>{{ t('polls.form.allowAddOptions') }}</strong><span class="choice__hint">{{ t('polls.form.allowAddOptionsHint') }}</span></span>
      </label>
      <label class="choice">
        <input v-model="form.anonymous" type="checkbox" class="choice__box" data-testid="anonymous">
        <span><strong>{{ t('polls.form.anonymous') }}</strong><span class="choice__hint">{{ t('polls.form.anonymousHint') }}</span></span>
      </label>

      <p v-if="failure" class="field__error" role="alert" data-testid="form-error">{{ failure }}</p>
      <div class="actions">
        <BaseButton type="submit" :loading="busy" data-testid="submit-poll">{{ busy ? t('polls.form.saving') : t('polls.form.submit') }}</BaseButton>
        <NuxtLink :to="`/spaces/${spaceId}/polls`" class="cancel">{{ t('common.cancel') }}</NuxtLink>
      </div>
    </form>
  </BaseCard>
</template>

<style scoped>
.form { display: grid; gap: var(--space-4); max-width: 640px; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; padding: 0; }
.field__input {
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  font-size: 1rem;
  min-width: 0;
  width: 100%;
}
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__hint { margin: var(--space-1) 0 0; color: var(--text-muted); font-size: 0.85rem; }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.group { display: grid; gap: var(--space-2); border: 0; margin: 0; padding: 0; min-width: 0; }
.choice { display: flex; align-items: flex-start; gap: var(--space-3); min-height: 44px; padding: var(--space-2) 0; cursor: pointer; }
.choice__box { width: 24px; height: 24px; margin: 10px 0 0; accent-color: var(--accent); flex: none; }
.choice__hint { display: block; color: var(--text-muted); font-size: 0.85rem; }
.options { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.option { display: flex; align-items: flex-end; gap: var(--space-2); }
.option__field { flex: 1 1 auto; }
.option__remove { flex: none; }
.actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.cancel { display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--space-3); }
</style>
