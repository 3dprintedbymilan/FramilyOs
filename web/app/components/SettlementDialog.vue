<script setup lang="ts">
import type { Settlement, SettlementField, SettlementFormState, SettlementPrefill } from '~/utils/expenses'
import type { CurrencyCode } from '~/utils/money'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, prefill: SettlementPrefill | null }>()
const emit = defineEmits<{ saved: [settlement: Settlement] }>()
const open = defineModel<boolean>({ default: false })

const { t, locale, meId } = useExpenseText()
const expensesApi = useExpensesApi(props.spaceId)

const members = ref<SpaceMember[]>([])
const membersState = ref<'idle' | 'loading' | 'ready' | 'failed'>('idle')
const form = reactive<SettlementFormState>({ from: '', to: '', amount: '', currency: 'EUR', date: '', note: '' })
const errors = reactive<Partial<Record<SettlementField, string>>>({})
const failure = ref('')
const busy = ref(false)

const currencies = computed(() => (currencyCodes.includes(form.currency as CurrencyCode) ? currencyCodes : [...currencyCodes, form.currency]))

async function loadMembers() {
  membersState.value = 'loading'
  try {
    members.value = await expensesApi.members()
    membersState.value = 'ready'
  }
  catch {
    membersState.value = 'failed'
  }
}

function reset() {
  for (const key of Object.keys(errors)) delete errors[key as SettlementField]
  failure.value = ''
  const prefill = props.prefill
  const me = meId.value ?? ''
  const from = prefill?.from ?? me
  const other = members.value.find((member) => member.userId !== from)?.userId ?? ''
  form.from = from
  form.to = prefill?.to ?? other
  form.amount = prefill?.amountMinor ? formatAmountInput(prefill.amountMinor, prefill.currency ?? 'EUR', locale.value) : ''
  form.currency = prefill?.currency ?? readLastCurrency()
  form.date = todayKey()
  form.note = ''
}

watch(open, async (value) => {
  if (!value) return
  if (membersState.value !== 'ready') await loadMembers()
  reset()
})

const fieldIds: Record<SettlementField, string> = {
  from: 'settle-from', to: 'settle-to', amount: 'settle-amount', currency: 'settle-currency', date: 'settle-date', note: 'settle-note',
}

function focusFirstError() {
  void nextTick(() => {
    const first = (Object.keys(fieldIds) as SettlementField[]).find((field) => errors[field])
    if (first) document.getElementById(fieldIds[first])?.focus()
  })
}

async function submit() {
  if (busy.value) return
  for (const key of Object.keys(errors)) delete errors[key as SettlementField]
  failure.value = ''
  const issues = validateSettlementForm(form, locale.value)
  for (const [field, issue] of Object.entries(issues)) errors[field as SettlementField] = t(`expenses.settlement.validation.${issue}`)
  if (Object.keys(issues).length) {
    focusFirstError()
    return
  }
  busy.value = true
  try {
    const saved = await expensesApi.recordSettlement(buildSettlementBody(form, locale.value))
    rememberCurrency(form.currency)
    emit('saved', saved)
    open.value = false
  }
  catch (caught) {
    const api = toApiError(caught)
    Object.assign(errors, mapSettlementFields(api.fields))
    if (api.code === 'unsupported_currency') errors.currency = t('expenses.form.validation.currencyUnsupported')
    if (api.status === 403) failure.value = t('expenses.settlement.forbidden')
    else if (!Object.keys(errors).length) failure.value = t('expenses.settlement.failed')
    focusFirstError()
  }
  finally {
    busy.value = false
  }
}

const memberLabel = (member: SpaceMember) => (member.userId === meId.value ? t('expenses.youNamed', { name: member.displayName }) : member.displayName)
</script>

<template>
  <BaseDialog v-model="open" :title="t('expenses.settlement.title')">
    <LoadingState v-if="membersState === 'loading' || membersState === 'idle'" />
    <ErrorState v-else-if="membersState === 'failed'" @retry="loadMembers" />
    <form v-else id="settlement-form" class="form" novalidate data-testid="settlement-form" @submit.prevent="submit">
      <div class="field">
        <label for="settle-from" class="field__label">{{ t('expenses.settlement.from') }}</label>
        <select id="settle-from" v-model="form.from" class="field__input" :aria-invalid="!!errors.from">
          <option v-for="member in members" :key="member.userId" :value="member.userId">{{ memberLabel(member) }}</option>
        </select>
        <p v-if="errors.from" class="field__error" role="alert">{{ errors.from }}</p>
      </div>
      <div class="field">
        <label for="settle-to" class="field__label">{{ t('expenses.settlement.to') }}</label>
        <select id="settle-to" v-model="form.to" class="field__input" :aria-invalid="!!errors.to">
          <option v-for="member in members" :key="member.userId" :value="member.userId">{{ memberLabel(member) }}</option>
        </select>
        <p v-if="errors.to" class="field__error" role="alert">{{ errors.to }}</p>
      </div>
      <div class="pair">
        <div class="field">
          <label for="settle-amount" class="field__label">{{ t('expenses.settlement.amount') }}</label>
          <input id="settle-amount" v-model="form.amount" class="field__input" type="text" inputmode="decimal" autocomplete="off" :aria-invalid="!!errors.amount">
          <p v-if="errors.amount" class="field__error" role="alert">{{ errors.amount }}</p>
        </div>
        <div class="field">
          <label for="settle-currency" class="field__label">{{ t('expenses.settlement.currency') }}</label>
          <select id="settle-currency" v-model="form.currency" class="field__input" :aria-invalid="!!errors.currency">
            <option v-for="code in currencies" :key="code" :value="code">{{ code }}</option>
          </select>
          <p v-if="errors.currency" class="field__error" role="alert">{{ errors.currency }}</p>
        </div>
      </div>
      <div class="field">
        <label for="settle-date" class="field__label">{{ t('expenses.settlement.date') }}</label>
        <input id="settle-date" v-model="form.date" class="field__input" type="date" :aria-invalid="!!errors.date">
        <p v-if="errors.date" class="field__error" role="alert">{{ errors.date }}</p>
      </div>
      <div class="field">
        <label for="settle-note" class="field__label">{{ t('expenses.settlement.note') }}</label>
        <input id="settle-note" v-model="form.note" class="field__input" type="text" maxlength="200" autocomplete="off" :aria-invalid="!!errors.note">
        <p v-if="errors.note" class="field__error" role="alert">{{ errors.note }}</p>
      </div>
      <p v-if="failure" class="field__error" role="alert" data-testid="settlement-failure">{{ failure }}</p>
    </form>
    <template #actions>
      <BaseButton variant="secondary" data-testid="settlement-cancel" @click="open = false">{{ t('common.cancel') }}</BaseButton>
      <BaseButton v-if="membersState === 'ready'" type="submit" form="settlement-form" :loading="busy" data-testid="save-settlement">
        {{ busy ? t('expenses.settlement.saving') : t('expenses.settlement.save') }}
      </BaseButton>
    </template>
  </BaseDialog>
</template>

<style scoped>
.form { display: grid; gap: var(--space-4); }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input {
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  width: 100%;
}
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.pair { display: grid; gap: var(--space-4); grid-template-columns: 2fr 1fr; }
</style>
