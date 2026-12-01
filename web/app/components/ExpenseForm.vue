<script setup lang="ts">
import type { Expense, ExpenseField, ExpenseFormState, SplitType } from '~/utils/expenses'
import type { CurrencyCode } from '~/utils/money'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, expense?: Expense }>()
const emit = defineEmits<{ saved: [expense: Expense] }>()

const { t, locale, meId, money } = useExpenseText()
const expensesApi = useExpensesApi(props.spaceId)

const editing = computed(() => !!props.expense)
const members = ref<SpaceMember[]>([])
const state = ref<'loading' | 'ready' | 'failed'>('loading')
const form = reactive<ExpenseFormState>(defaultExpenseForm([], '', 'EUR', ''))
const manual = reactive<Record<'Percentage' | 'Exact', boolean>>({ Percentage: false, Exact: false })
let initial = ''
let saved = false

const errors = reactive<Partial<Record<ExpenseField, string>>>({})
const failure = ref('')
const busy = ref(false)
const amountTouched = ref(false)

const currencies = computed(() => (currencyCodes.includes(form.currency as CurrencyCode) ? currencyCodes : [...currencyCodes, form.currency]))
const preview = computed(() => computePreview(form, locale.value))
const dirty = computed(() => state.value === 'ready' && JSON.stringify(form) !== initial)
const memberIds = computed(() => members.value.map((member) => member.userId))

const amountHint = computed(() => {
  if (!amountTouched.value || errors.amount || !form.amount.trim()) return ''
  const parsed = parsedTotal(form, locale.value)
  return parsed === null ? t('expenses.form.validation.amountInvalid') : ''
})

async function load() {
  state.value = 'loading'
  try {
    members.value = await expensesApi.members()
  }
  catch {
    state.value = 'failed'
    return
  }
  const ids = memberIds.value
  if (props.expense) {
    Object.assign(form, expenseToForm(props.expense, locale.value, ids))
    if (props.expense.splitType !== 'Equal') manual[props.expense.splitType] = true
  }
  else {
    Object.assign(form, defaultExpenseForm(ids, meId.value ?? '', readLastCurrency(), todayKey()))
  }
  initial = JSON.stringify(form)
  state.value = 'ready'
}

onMounted(() => {
  void load()
})

watch(() => [form.splitType, form.participants.join(','), form.amount, form.currency].join('|'), () => {
  if (state.value !== 'ready') return
  if (form.splitType === 'Percentage' && !manual.Percentage) form.percents = defaultSplitInputs(form, locale.value).percents
  if (form.splitType === 'Exact' && !manual.Exact) form.exacts = defaultSplitInputs(form, locale.value).exacts
})

function setSplit(type: SplitType) {
  form.splitType = type
}

function isSelected(userId: string): boolean {
  return form.participants.includes(userId)
}

function toggle(userId: string) {
  const next = new Set(form.participants)
  if (next.has(userId)) next.delete(userId)
  else next.add(userId)
  form.participants = memberIds.value.filter((id) => next.has(id))
}

function onPercent(userId: string, event: Event) {
  manual.Percentage = true
  form.percents[userId] = (event.target as HTMLInputElement).value
}

function onExact(userId: string, event: Event) {
  manual.Exact = true
  form.exacts[userId] = (event.target as HTMLInputElement).value
}

function nameOf(member: SpaceMember): string {
  return member.userId === meId.value ? t('expenses.youNamed', { name: member.displayName }) : member.displayName
}

function shareText(userId: string): string {
  const amount = preview.value.shares[userId]
  if (amount === undefined) return '–'
  if (form.splitType === 'Exact' && !(form.exacts[userId] ?? '').trim()) return '–'
  return money(amount, form.currency)
}

const remainingText = computed(() => {
  const view = preview.value
  if (form.splitType === 'Equal') return ''
  if (form.splitType === 'Exact' && view.total === null) return t('expenses.form.exactNeedsAmount')
  if (view.remaining === null) return ''
  if (form.splitType === 'Percentage') {
    const label = formatPercent(Math.abs(view.remaining), locale.value)
    return view.remaining === 0 ? t('expenses.form.percentDone') : view.remaining > 0 ? t('expenses.form.percentLeft', { amount: label }) : t('expenses.form.percentOver', { amount: label })
  }
  if (!view.inputsValid) return t('expenses.form.validation.exactInvalid')
  const label = money(Math.abs(view.remaining), form.currency)
  return view.remaining === 0 && view.complete ? t('expenses.form.exactDone') : view.remaining > 0 ? t('expenses.form.exactLeft', { amount: label }) : view.remaining < 0 ? t('expenses.form.exactOver', { amount: label }) : t('expenses.form.exactNeedsAmount')
})

const remainingTone = computed(() => {
  const view = preview.value
  if (form.splitType === 'Equal' || view.remaining === null) return 'neutral'
  return view.remaining === 0 ? 'ok' : view.remaining < 0 ? 'over' : 'left'
})

const fieldIds: Record<ExpenseField, string> = {
  description: 'expense-description',
  amount: 'expense-amount',
  currency: 'expense-currency',
  date: 'expense-date',
  paidBy: 'expense-paid-by',
  split: 'expense-split',
}

function focusFirstError() {
  void nextTick(() => {
    const first = (Object.keys(fieldIds) as ExpenseField[]).find((field) => errors[field])
    if (first) document.getElementById(fieldIds[first])?.focus()
  })
}

function clearErrors() {
  for (const key of Object.keys(errors)) delete errors[key as ExpenseField]
}

async function submit() {
  if (busy.value) return
  clearErrors()
  failure.value = ''
  amountTouched.value = true
  const issues = validateExpenseForm(form, locale.value)
  for (const [field, issue] of Object.entries(issues)) errors[field as ExpenseField] = t(`expenses.form.validation.${issue}`)
  if (Object.keys(issues).length) {
    focusFirstError()
    return
  }
  busy.value = true
  try {
    const body = buildExpenseBody(form, locale.value)
    const result = props.expense ? await expensesApi.update(props.expense.id, body) : await expensesApi.create(body)
    saved = true
    rememberCurrency(form.currency)
    emit('saved', result)
  }
  catch (caught) {
    const api = toApiError(caught)
    Object.assign(errors, mapExpenseFields(api.fields))
    const codeField = api.code ? serverCodeFields[api.code] : undefined
    if (api.code && codeField) errors[codeField] = t(`expenses.form.codes.${api.code}`)
    if (api.status === 409) failure.value = t('expenses.form.conflict')
    else if (api.status === 403) failure.value = t('expenses.form.forbidden')
    else if (api.status === 404) failure.value = t('expenses.form.gone')
    else if (!Object.keys(errors).length) failure.value = t('expenses.form.failed')
    focusFirstError()
  }
  finally {
    busy.value = false
  }
}

onBeforeRouteLeave(() => {
  if (dirty.value && !saved && !window.confirm(t('expenses.form.unsaved'))) return false
})

function onBeforeUnload(event: BeforeUnloadEvent) {
  if (dirty.value && !saved) event.preventDefault()
}

onMounted(() => window.addEventListener('beforeunload', onBeforeUnload))
onBeforeUnmount(() => window.removeEventListener('beforeunload', onBeforeUnload))
</script>

<template>
  <LoadingState v-if="state === 'loading'" />
  <BaseCard v-else-if="state === 'failed'"><ErrorState @retry="load" /></BaseCard>
  <BaseCard v-else>
    <form class="form" novalidate data-testid="expense-form" @submit.prevent="submit">
      <div class="field">
        <label for="expense-description" class="field__label">{{ t('expenses.form.description') }}</label>
        <input
          id="expense-description"
          v-model="form.description"
          class="field__input"
          type="text"
          maxlength="120"
          autocomplete="off"
          :aria-invalid="!!errors.description"
          :aria-describedby="errors.description ? 'expense-description-error' : undefined"
        >
        <p v-if="errors.description" id="expense-description-error" class="field__error" role="alert">{{ errors.description }}</p>
      </div>

      <div class="pair pair--amount">
        <div class="field">
          <label for="expense-amount" class="field__label">{{ t('expenses.form.amount') }}</label>
          <input
            id="expense-amount"
            v-model="form.amount"
            class="field__input"
            type="text"
            inputmode="decimal"
            autocomplete="off"
            :aria-invalid="!!errors.amount || !!amountHint"
            :aria-describedby="errors.amount || amountHint ? 'expense-amount-error' : undefined"
            @blur="amountTouched = true"
          >
          <p v-if="errors.amount || amountHint" id="expense-amount-error" class="field__error" role="alert">{{ errors.amount || amountHint }}</p>
        </div>
        <div class="field">
          <label for="expense-currency" class="field__label">{{ t('expenses.form.currency') }}</label>
          <select id="expense-currency" v-model="form.currency" class="field__input" :aria-invalid="!!errors.currency" :aria-describedby="errors.currency ? 'expense-currency-error' : undefined">
            <option v-for="code in currencies" :key="code" :value="code">{{ code }}</option>
          </select>
          <p v-if="errors.currency" id="expense-currency-error" class="field__error" role="alert">{{ errors.currency }}</p>
        </div>
      </div>

      <div class="pair">
        <div class="field">
          <label for="expense-date" class="field__label">{{ t('expenses.form.date') }}</label>
          <input id="expense-date" v-model="form.date" class="field__input" type="date" :aria-invalid="!!errors.date" :aria-describedby="errors.date ? 'expense-date-error' : undefined">
          <p v-if="errors.date" id="expense-date-error" class="field__error" role="alert">{{ errors.date }}</p>
        </div>
        <div class="field">
          <label for="expense-paid-by" class="field__label">{{ t('expenses.form.paidBy') }}</label>
          <select id="expense-paid-by" v-model="form.paidBy" class="field__input" :aria-invalid="!!errors.paidBy" :aria-describedby="errors.paidBy ? 'expense-paid-by-error' : undefined">
            <option v-for="member in members" :key="member.userId" :value="member.userId">{{ nameOf(member) }}</option>
          </select>
          <p v-if="errors.paidBy" id="expense-paid-by-error" class="field__error" role="alert">{{ errors.paidBy }}</p>
        </div>
      </div>

      <fieldset class="split">
        <legend class="field__label">{{ t('expenses.form.splitLegend') }}</legend>
        <div id="expense-split" class="segments" role="group" tabindex="-1" :aria-label="t('expenses.form.splitType')">
          <button
            v-for="type in splitTypes"
            :key="type"
            type="button"
            class="segments__btn"
            :aria-pressed="form.splitType === type"
            :data-testid="`split-${type.toLowerCase()}`"
            @click="setSplit(type)"
          >
            {{ t(`expenses.splitTypes.${type}`) }}
          </button>
        </div>
        <p class="field__hint">{{ t(`expenses.form.splitHint.${form.splitType}`) }}</p>

        <ul class="people" :aria-label="t('expenses.form.participants')">
          <li v-for="member in members" :key="member.userId" class="person" :data-testid="`participant-${member.userId}`">
            <label class="person__check">
              <input type="checkbox" class="person__box" :checked="isSelected(member.userId)" :data-testid="`include-${member.userId}`" @change="toggle(member.userId)">
              <span class="person__name">{{ nameOf(member) }}</span>
            </label>
            <template v-if="isSelected(member.userId)">
              <span v-if="form.splitType === 'Percentage'" class="person__input">
                <input
                  class="field__input"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  :value="form.percents[member.userId] ?? ''"
                  :aria-label="t('expenses.form.percentFor', { name: member.displayName })"
                  :data-testid="`percent-${member.userId}`"
                  @input="onPercent(member.userId, $event)"
                >
                <span aria-hidden="true">%</span>
              </span>
              <span v-else-if="form.splitType === 'Exact'" class="person__input">
                <input
                  class="field__input"
                  type="text"
                  inputmode="decimal"
                  autocomplete="off"
                  :value="form.exacts[member.userId] ?? ''"
                  :aria-label="t('expenses.form.amountFor', { name: member.displayName })"
                  :data-testid="`exact-${member.userId}`"
                  @input="onExact(member.userId, $event)"
                >
              </span>
              <span class="person__share" :data-testid="`share-${member.userId}`">{{ shareText(member.userId) }}</span>
            </template>
          </li>
        </ul>

        <p v-if="remainingText" class="remaining" :class="`remaining--${remainingTone}`" role="status" data-testid="split-remaining">{{ remainingText }}</p>
        <p v-if="errors.split" id="expense-split-error" class="field__error" role="alert" data-testid="split-error">{{ errors.split }}</p>
      </fieldset>

      <p v-if="failure" class="field__error" role="alert" data-testid="form-failure">{{ failure }}</p>

      <div class="actions">
        <BaseButton type="submit" :loading="busy" data-testid="save-expense">
          {{ busy ? t('expenses.form.saving') : (editing ? t('expenses.form.save') : t('expenses.form.create')) }}
        </BaseButton>
        <NuxtLink :to="editing ? `/spaces/${spaceId}/expenses/${expense!.id}` : `/spaces/${spaceId}/expenses`" class="cancel">{{ t('common.cancel') }}</NuxtLink>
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
  width: 100%;
  min-width: 0;
}
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__hint { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.pair { display: grid; gap: var(--space-4); }
.pair--amount { grid-template-columns: minmax(0, 2fr) minmax(0, 1fr); }
@media (min-width: 640px) {
  .pair { grid-template-columns: 1fr 1fr; }
  .pair--amount { grid-template-columns: minmax(0, 2fr) minmax(0, 1fr); }
}
.split { display: grid; gap: var(--space-3); border: 0; margin: 0; padding: 0; min-width: 0; }
.segments { display: flex; border: 1px solid var(--border); border-radius: var(--radius-md); overflow: hidden; }
.segments:focus { outline: none; }
.segments__btn {
  flex: 1 1 0;
  min-height: 44px;
  padding: 0 var(--space-2);
  border: 0;
  background: var(--surface);
  color: var(--text-muted);
  font: inherit;
  cursor: pointer;
}
.segments__btn[aria-pressed='true'] { background: var(--accent); color: var(--accent-contrast); font-weight: 700; }
.people { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-2); }
.person {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2) var(--space-3);
  padding: var(--space-2) var(--space-3);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
  background: var(--surface);
}
.person__check { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; flex: 1 1 100%; cursor: pointer; min-width: 0; }
.person__box { width: 24px; height: 24px; accent-color: var(--accent); flex: none; }
.person__name { min-width: 0; overflow-wrap: anywhere; font-weight: 600; }
.person__input { display: inline-flex; align-items: center; gap: var(--space-1); flex: 1 1 8rem; max-width: 12rem; }
.person__share { margin-left: auto; font-variant-numeric: tabular-nums; font-weight: 700; }
@media (min-width: 640px) {
  .person__check { flex: 1 1 12rem; }
}
.remaining { margin: 0; padding: var(--space-2) var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); font-weight: 600; }
.remaining--ok { color: var(--success); border-color: var(--success); }
.remaining--left { color: var(--warning); border-color: var(--warning); }
.remaining--over { color: var(--danger); border-color: var(--danger); }
.actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.cancel { display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--space-3); }
</style>
