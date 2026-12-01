<script setup lang="ts">
import type { Expense } from '~/utils/expenses'

const props = defineProps<{ spaceId: string }>()

const { t, meId, who, money, day } = useExpenseText()
const expensesApi = useExpensesApi(props.spaceId)
const list = usePagedList<Expense>((cursor) => expensesApi.list(cursor), (item) => item.id)

onMounted(() => {
  void list.load()
})

function share(expense: Expense): string {
  const mine = myShareOf(expense, meId.value)
  return mine === null ? t('expenses.notInvolved') : t('expenses.yourShare', { amount: money(mine, expense.currency) })
}
</script>

<template>
  <div class="list">
    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length" data-testid="expenses-empty">
      <EmptyState :title="t('expenses.emptyTitle')" :hint="t('expenses.emptyHint')" />
    </BaseCard>
    <template v-else>
      <ul class="rows" data-testid="expense-list">
        <li v-for="expense in list.items.value" :key="expense.id">
          <NuxtLink :to="`/spaces/${spaceId}/expenses/${expense.id}`" class="row" data-testid="expense-row">
            <span class="row__main">
              <span class="row__title" data-testid="expense-description">{{ expense.description }}</span>
              <span class="row__meta" data-testid="expense-paid-by">{{ t('expenses.paidByOn', { name: who(expense.paidBy), date: day(expense.date) }) }}</span>
            </span>
            <span class="row__amounts">
              <span class="row__total" data-testid="expense-amount">{{ money(expense.amountMinor, expense.currency) }}</span>
              <span class="row__share" data-testid="expense-my-share">{{ share(expense) }}</span>
            </span>
          </NuxtLink>
        </li>
      </ul>
      <div v-if="list.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t('expenses.loadingMore') : t('expenses.loadMore') }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="more__error" role="alert">{{ t('expenses.loadMoreFailed') }}</p>
      </div>
    </template>
  </div>
</template>

<style scoped>
.list { display: grid; gap: var(--space-4); }
.rows { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  min-height: 64px;
  padding: var(--space-3) var(--space-4);
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
  color: var(--text);
  text-decoration: none;
}
@media (hover: hover) {
  .row:hover { border-color: var(--accent); }
}
.row__main { display: grid; gap: 2px; min-width: 0; }
.row__title { font-weight: 700; overflow-wrap: anywhere; }
.row__meta, .row__share { color: var(--text-muted); font-size: 0.875rem; }
.row__amounts { display: grid; justify-items: end; gap: 2px; flex: none; text-align: right; }
.row__total { font-weight: 700; font-variant-numeric: tabular-nums; }
.more { display: grid; justify-items: center; gap: var(--space-2); }
.more__error { margin: 0; color: var(--danger); }
</style>
