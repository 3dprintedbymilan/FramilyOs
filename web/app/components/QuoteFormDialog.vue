<script setup lang="ts">
import type { Quote, QuoteFormErrors, QuoteFormState } from '~/utils/quotes'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, members: SpaceMember[], quote?: Quote | null }>()
const emit = defineEmits<{ saved: [quote: Quote] }>()
const open = defineModel<boolean>({ default: false })

const { t, meId } = useAuthorText()
const quotesApi = useQuotesApi(props.spaceId)
const zone = localTimeZone()

const form = reactive<QuoteFormState>(defaultQuoteForm())
const errors = ref<QuoteFormErrors>({})
const serverErrors = ref<QuoteFormErrors>({})
const failure = ref('')
const busy = ref(false)

const editing = computed(() => !!props.quote)
const textError = (field: keyof QuoteFormErrors) => (errors.value[field] ? t(errors.value[field]!) : serverErrors.value[field] ?? '')

watch(open, (value) => {
  if (!value) return
  Object.assign(form, props.quote ? quoteToForm(props.quote, props.members.map((member) => member.userId)) : defaultQuoteForm())
  errors.value = {}
  serverErrors.value = {}
  failure.value = ''
})

const ids: Record<keyof QuoteFormErrors, string> = {
  text: 'quote-text',
  attribution: 'quote-attribution',
  name: 'quote-name',
  saidOn: 'quote-said-on',
  context: 'quote-context',
}

function focusFirstError() {
  void nextTick(() => {
    const first = (Object.keys(ids) as (keyof QuoteFormErrors)[]).find((field) => errors.value[field])
    if (first) document.getElementById(ids[first])?.focus()
  })
}

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  errors.value = validateQuoteForm(form, new Date(), zone)
  if (Object.keys(errors.value).length) {
    focusFirstError()
    return
  }
  busy.value = true
  try {
    const body = buildQuoteBody(form)
    const saved = props.quote ? await quotesApi.update(props.quote.id, body) : await quotesApi.create(body)
    open.value = false
    emit('saved', saved)
  }
  catch (caught) {
    const error = toApiError(caught)
    const mapped: QuoteFormErrors = {}
    for (const [field, message] of Object.entries(error.fields)) {
      const slot = serverFieldToQuoteField(field)
      if (slot && !mapped[slot]) mapped[slot] = message
    }
    serverErrors.value = mapped
    if (!Object.keys(mapped).length) failure.value = t(quoteErrorKey(error, 'quotes.form.saveFailed'))
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <BaseDialog v-model="open" :title="editing ? t('quotes.form.editTitle') : t('quotes.form.createTitle')">
    <form id="quote-form" class="form" novalidate data-testid="quote-form" @submit.prevent="submit">
      <div class="field">
        <label for="quote-text" class="field__label">{{ t('quotes.form.text') }}</label>
        <textarea id="quote-text" v-model="form.text" class="field__input field__input--area" rows="3" maxlength="500" :aria-invalid="!!textError('text')" :aria-describedby="textError('text') ? 'quote-text-error' : undefined" />
        <p v-if="textError('text')" id="quote-text-error" class="field__error" role="alert" data-testid="error-text">{{ textError('text') }}</p>
      </div>

      <div class="field">
        <label for="quote-attribution" class="field__label">{{ t('quotes.form.who') }}</label>
        <select id="quote-attribution" v-model="form.attribution" class="field__input" :aria-invalid="!!textError('attribution')" :aria-describedby="textError('attribution') ? 'quote-attribution-error' : undefined">
          <option value="">{{ t('quotes.form.whoNobody') }}</option>
          <option v-for="member in members" :key="member.userId" :value="member.userId">{{ member.userId === meId ? t('quotes.form.whoMe', { name: member.displayName }) : member.displayName }}</option>
          <option :value="otherAttribution">{{ t('quotes.form.whoOther') }}</option>
        </select>
        <p v-if="textError('attribution')" id="quote-attribution-error" class="field__error" role="alert">{{ textError('attribution') }}</p>
      </div>

      <div v-if="form.attribution === otherAttribution" class="field">
        <label for="quote-name" class="field__label">{{ t('quotes.form.name') }}</label>
        <input id="quote-name" v-model="form.name" class="field__input" type="text" maxlength="60" autocomplete="off" :aria-invalid="!!textError('name')" :aria-describedby="textError('name') ? 'quote-name-error' : undefined">
        <p v-if="textError('name')" id="quote-name-error" class="field__error" role="alert" data-testid="error-name">{{ textError('name') }}</p>
      </div>

      <div class="field">
        <label for="quote-said-on" class="field__label">{{ t('quotes.form.saidOn') }}</label>
        <input id="quote-said-on" v-model="form.saidOn" class="field__input" type="date" :aria-invalid="!!textError('saidOn')" :aria-describedby="textError('saidOn') ? 'quote-said-on-error' : undefined">
        <p v-if="textError('saidOn')" id="quote-said-on-error" class="field__error" role="alert" data-testid="error-said-on">{{ textError('saidOn') }}</p>
      </div>

      <div class="field">
        <label for="quote-context" class="field__label">{{ t('quotes.form.context') }}</label>
        <input id="quote-context" v-model="form.context" class="field__input" type="text" maxlength="300" autocomplete="off" :aria-invalid="!!textError('context')" :aria-describedby="textError('context') ? 'quote-context-error' : undefined">
        <p v-if="textError('context')" id="quote-context-error" class="field__error" role="alert">{{ textError('context') }}</p>
      </div>

      <p v-if="failure" class="field__error" role="alert" data-testid="form-error">{{ failure }}</p>
    </form>
    <template #actions>
      <BaseButton variant="secondary" data-testid="cancel-quote" @click="open = false">{{ t('common.cancel') }}</BaseButton>
      <BaseButton type="submit" form="quote-form" :loading="busy" data-testid="submit-quote">{{ busy ? t('quotes.form.saving') : t('quotes.form.save') }}</BaseButton>
    </template>
  </BaseDialog>
</template>

<style scoped>
.form { display: grid; gap: var(--space-3); width: 400px; max-width: 100%; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; min-width: 0; width: 100%; }
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
</style>
