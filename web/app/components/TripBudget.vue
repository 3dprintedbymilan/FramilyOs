<script setup lang="ts">
import type { BudgetSummary, Trip } from '~/utils/trips'
import { bookingIconPaths, budgetProgress, normalizeBudget, shareOfMax } from '~/utils/trips'
import { formatMoney } from '~/utils/money'

const props = defineProps<{ spaceId: string, trip: Trip }>()

const { t } = useI18n()
const locale = useDateLocale()
const { who } = useAuthorText()
const tripsApi = useTripsApi(props.spaceId)

const budget = ref<BudgetSummary | null>(null)
const loading = ref(true)
const failed = ref(false)

const money = (cents: number) => formatMoney(cents, props.trip.currency, locale.value)
const progress = computed(() => (budget.value ? budgetProgress(budget.value.spentCents, budget.value.budgetCents) : null))
const summary = computed(() => {
  if (!budget.value || !progress.value) return ''
  if (budget.value.budgetCents === null) return t('trips.budget.noBudgetSpent', { spent: money(budget.value.spentCents) })
  return t('trips.budget.spentOf', { spent: money(budget.value.spentCents), budget: money(budget.value.budgetCents), percent: progress.value.percent })
})
const remainingText = computed(() => {
  const value = progress.value
  if (!budget.value || !value || budget.value.budgetCents === null) return ''
  return value.over ? t('trips.budget.over', { amount: money(value.overCents) }) : t('trips.budget.remaining', { amount: money(value.remainingCents ?? 0) })
})
const kindMax = computed(() => budget.value?.byKind.map((row) => row.cents) ?? [])
const personMax = computed(() => budget.value?.byPerson.map((row) => row.paidCents) ?? [])

async function load() {
  loading.value = true
  failed.value = false
  try {
    budget.value = normalizeBudget(await tripsApi.budget(props.trip.id))
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="tp-stack">
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed || !budget || !progress"><ErrorState :message="t('trips.budget.loadFailed')" @retry="load" /></BaseCard>
    <template v-else>
      <BaseCard>
        <h3 class="title">{{ t('trips.budget.title') }}</h3>
        <div
          v-if="budget.budgetCents !== null"
          class="tp-meter"
          role="progressbar"
          :aria-valuemin="0"
          :aria-valuemax="100"
          :aria-valuenow="progress.percent"
          :aria-valuetext="summary"
          :aria-label="t('trips.budget.progressLabel')"
          data-testid="budget-meter"
        >
          <div class="tp-meter__fill" :class="{ 'tp-meter__fill--over': progress.over }" :style="{ width: `${progress.percent}%` }" />
        </div>
        <p class="summary" data-testid="budget-summary">{{ summary }}</p>
        <p v-if="remainingText" class="remaining" :class="{ 'remaining--over': progress.over }" data-testid="budget-remaining">{{ remainingText }}</p>
        <p v-else class="tp-hint">{{ t('trips.budget.setBudgetHint') }}</p>
      </BaseCard>

      <BaseCard v-if="!budget.byKind.length && !budget.byPerson.length" data-testid="budget-empty">
        <EmptyState :title="t('trips.budget.emptyTitle')" :hint="t('trips.budget.emptyHint')" />
      </BaseCard>

      <BaseCard v-if="budget.byKind.length">
        <h3 class="title">{{ t('trips.budget.byKind') }}</h3>
        <ul class="rows" data-testid="budget-by-kind">
          <li v-for="row in budget.byKind" :key="row.kind" class="row" data-testid="budget-kind-row">
            <svg class="tp-icon" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="bookingIconPaths[row.kind]" /></svg>
            <span class="row__label">{{ t(`trips.bookings.kinds.${row.kind}`) }}</span>
            <strong class="row__value">{{ money(row.cents) }}</strong>
            <span class="row__bar tp-meter" aria-hidden="true"><span class="tp-meter__fill" :style="{ width: `${shareOfMax(row.cents, kindMax)}%` }" /></span>
          </li>
        </ul>
      </BaseCard>

      <BaseCard v-if="budget.byPerson.length">
        <h3 class="title">{{ t('trips.budget.byPerson') }}</h3>
        <ul class="rows" data-testid="budget-by-person">
          <li v-for="(row, index) in budget.byPerson" :key="row.user.userId ?? `p${index}`" class="row" data-testid="budget-person-row">
            <MemberAvatar :name="who(row.user)" />
            <span class="row__label">{{ who(row.user) }}</span>
            <strong class="row__value">{{ t('trips.budget.paid', { amount: money(row.paidCents) }) }}</strong>
            <span class="row__bar tp-meter" aria-hidden="true"><span class="tp-meter__fill" :style="{ width: `${shareOfMax(row.paidCents, personMax)}%` }" /></span>
          </li>
        </ul>
      </BaseCard>
    </template>
  </div>
</template>

<style scoped>
.title { margin: 0 0 var(--space-3); font-size: 1rem; }
.summary { margin: var(--space-2) 0 0; font-weight: 600; overflow-wrap: anywhere; }
.remaining { margin: var(--space-1) 0 0; color: var(--text-muted); }
.remaining--over { color: var(--danger); font-weight: 600; }
.rows { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.row { display: grid; grid-template-columns: auto minmax(0, 1fr) auto; align-items: center; gap: var(--space-2) var(--space-3); }
.row__label { overflow-wrap: anywhere; }
.row__bar { grid-column: 1 / -1; height: 8px; }
</style>
