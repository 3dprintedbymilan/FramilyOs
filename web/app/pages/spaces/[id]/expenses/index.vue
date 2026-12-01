<script setup lang="ts">
import type { SettlementPrefill } from '~/utils/expenses'

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const id = String(route.params.id)
useHead({ title: t('nav.expenses') })

const tabs = ['expenses', 'balances', 'payments'] as const
type Tab = (typeof tabs)[number]
const tab = computed<Tab>(() => (tabs as readonly string[]).includes(String(route.query.tab)) ? (route.query.tab as Tab) : 'expenses')

function select(next: Tab) {
  void router.replace({ query: next === 'expenses' ? {} : { tab: next } })
}

function onKeydown(event: KeyboardEvent) {
  const index = tabs.indexOf(tab.value)
  const move = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0
  if (!move) return
  event.preventDefault()
  const next = tabs[(index + move + tabs.length) % tabs.length]!
  select(next)
  void nextTick(() => document.getElementById(`tab-${next}`)?.focus())
}

const dialogOpen = ref(false)
const prefill = ref<SettlementPrefill | null>(null)
const version = ref(0)

function openSettlement(next: SettlementPrefill | null) {
  prefill.value = next
  dialogOpen.value = true
}

function onSettlementSaved() {
  version.value += 1
}
</script>

<template>
  <ExpensesShell>
    <div class="head">
      <h2>{{ t('nav.expenses') }}</h2>
      <div class="head__actions">
        <BaseButton variant="secondary" data-testid="record-payment" @click="openSettlement(null)">{{ t('expenses.balances.recordPayment') }}</BaseButton>
        <NuxtLink :to="`/spaces/${id}/expenses/new`" class="new" data-testid="new-expense">{{ t('expenses.add') }}</NuxtLink>
      </div>
    </div>

    <div class="tabs" role="tablist" :aria-label="t('expenses.tabsLabel')" @keydown="onKeydown">
      <button
        v-for="option in tabs"
        :id="`tab-${option}`"
        :key="option"
        type="button"
        role="tab"
        class="tabs__btn"
        :aria-selected="tab === option"
        :aria-controls="`panel-${option}`"
        :tabindex="tab === option ? 0 : -1"
        :data-testid="`tab-${option}`"
        @click="select(option)"
      >
        {{ t(`expenses.tabs.${option}`) }}
      </button>
    </div>

    <div :id="`panel-${tab}`" role="tabpanel" :aria-labelledby="`tab-${tab}`">
      <ExpenseList v-if="tab === 'expenses'" :space-id="id" />
      <ExpenseBalances v-else-if="tab === 'balances'" :key="`balances-${version}`" :space-id="id" @settle="openSettlement" />
      <SettlementList v-else :key="`payments-${version}`" :space-id="id" />
    </div>

    <SettlementDialog v-model="dialogOpen" :space-id="id" :prefill="prefill" @saved="onSettlementSaved" />
  </ExpensesShell>
</template>

<style scoped>
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
.head__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.new {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  background: var(--accent);
  color: var(--accent-contrast);
  font-weight: 600;
  text-decoration: none;
}
.tabs { display: flex; border: 1px solid var(--border); border-radius: var(--radius-md); overflow: hidden; }
.tabs__btn {
  flex: 1 1 0;
  min-height: 44px;
  padding: 0 var(--space-3);
  border: 0;
  background: var(--surface);
  color: var(--text-muted);
  font: inherit;
  cursor: pointer;
}
.tabs__btn[aria-selected='true'] { background: var(--accent); color: var(--accent-contrast); font-weight: 700; }
@media (min-width: 640px) {
  .tabs { display: inline-flex; justify-self: start; }
  .tabs__btn { flex: none; min-width: 120px; }
}
</style>
