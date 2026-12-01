<script setup lang="ts">
import type { Expense } from '~/utils/expenses'

const props = defineProps<{ spaceId: string, expenseId: string }>()

const router = useRouter()
const { t, locale, who, money, day } = useExpenseText()
const expensesApi = useExpensesApi(props.spaceId)

const expense = ref<Expense | null>(null)
const loading = ref(true)
const notFound = ref(false)
const failed = ref(false)
const confirmOpen = ref(false)
const deleting = ref(false)
const deleteFailed = ref(false)

async function load() {
  loading.value = true
  notFound.value = false
  failed.value = false
  try {
    expense.value = await expensesApi.get(props.expenseId)
  }
  catch (caught) {
    const status = toApiError(caught).status
    if (status === 404 || status === 403) notFound.value = true
    else failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function confirmDelete() {
  if (deleting.value) return
  deleting.value = true
  deleteFailed.value = false
  try {
    await expensesApi.remove(props.expenseId)
    confirmOpen.value = false
    await router.push(`/spaces/${props.spaceId}/expenses`)
  }
  catch (caught) {
    if (toApiError(caught).status === 404) await router.push(`/spaces/${props.spaceId}/expenses`)
    else deleteFailed.value = true
  }
  finally {
    deleting.value = false
  }
}

const updated = computed(() => {
  const value = expense.value?.updatedAt
  return value ? new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(value)) : ''
})

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="detail">
    <NuxtLink :to="`/spaces/${spaceId}/expenses`" class="tap-link">{{ t('expenses.detail.backToList') }}</NuxtLink>
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="expense-not-found">
      <EmptyState :title="t('expenses.detail.notFoundTitle')" :hint="t('expenses.detail.notFoundHint')" />
    </BaseCard>
    <BaseCard v-else-if="failed || !expense"><ErrorState @retry="load" /></BaseCard>
    <template v-else>
      <BaseCard data-testid="expense-detail">
        <div class="head">
          <div class="head__main">
            <h2 data-testid="detail-description">{{ expense.description }}</h2>
            <p class="amount" data-testid="detail-amount">{{ money(expense.amountMinor, expense.currency) }}</p>
          </div>
          <div v-if="expense.canManage" class="head__actions">
            <NuxtLink :to="`/spaces/${spaceId}/expenses/${expense.id}/edit`" class="edit" data-testid="edit-expense">{{ t('expenses.edit') }}</NuxtLink>
            <BaseButton variant="secondary" data-testid="delete-expense" @click="confirmOpen = true">{{ t('expenses.delete') }}</BaseButton>
          </div>
        </div>
        <dl class="facts">
          <div><dt>{{ t('expenses.detail.paidBy') }}</dt><dd data-testid="detail-paid-by">{{ who(expense.paidBy) }}</dd></div>
          <div><dt>{{ t('expenses.detail.date') }}</dt><dd>{{ day(expense.date) }}</dd></div>
          <div><dt>{{ t('expenses.detail.split') }}</dt><dd data-testid="detail-split">{{ t(`expenses.splitTypes.${expense.splitType}`) }}</dd></div>
          <div><dt>{{ t('expenses.detail.addedBy') }}</dt><dd>{{ who(expense.createdBy) }}</dd></div>
          <div v-if="updated"><dt>{{ t('expenses.detail.updated') }}</dt><dd>{{ updated }}</dd></div>
        </dl>
      </BaseCard>

      <BaseCard>
        <h3>{{ t('expenses.detail.sharesTitle') }}</h3>
        <div class="table-wrap">
          <table class="table" data-testid="shares-table">
            <caption class="visually-hidden">{{ t('expenses.detail.sharesTitle') }}</caption>
            <thead>
              <tr>
                <th scope="col">{{ t('expenses.detail.person') }}</th>
                <th v-if="expense.splitType === 'Percentage'" scope="col" class="num">{{ t('expenses.detail.percent') }}</th>
                <th scope="col" class="num">{{ t('expenses.detail.amount') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="(share, index) in expense.shares" :key="share.user.userId ?? `former-${index}`" data-testid="share-row">
                <td>{{ who(share.user) }}</td>
                <td v-if="expense.splitType === 'Percentage'" class="num">{{ share.percentBasisPoints === null ? '' : formatPercent(share.percentBasisPoints, locale) }}</td>
                <td class="num">{{ money(share.amountMinor, expense.currency) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </BaseCard>

      <BaseDialog v-model="confirmOpen" :title="t('expenses.deleteTitle')">
        <p>{{ t('expenses.deleteHint', { description: expense.description }) }}</p>
        <p v-if="deleteFailed" class="error" role="alert" data-testid="delete-failed">{{ t('expenses.deleteFailed') }}</p>
        <template #actions>
          <BaseButton variant="secondary" data-testid="cancel-delete" @click="confirmOpen = false">{{ t('common.cancel') }}</BaseButton>
          <BaseButton :loading="deleting" data-testid="confirm-delete" @click="confirmDelete">{{ t('expenses.delete') }}</BaseButton>
        </template>
      </BaseDialog>
    </template>
  </div>
</template>

<style scoped>
.detail { display: grid; gap: var(--space-4); }
.head { display: flex; flex-wrap: wrap; justify-content: space-between; gap: var(--space-4); }
.head__main { min-width: 0; flex: 1 1 14rem; }
.head h2 { margin: 0 0 var(--space-2); overflow-wrap: anywhere; }
.amount { margin: 0; font-size: 1.75rem; font-weight: 800; font-variant-numeric: tabular-nums; }
.head__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: flex-start; }
.edit {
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
.facts { display: grid; gap: var(--space-3); margin: var(--space-4) 0 0; grid-template-columns: repeat(auto-fit, minmax(10rem, 1fr)); }
.facts dt { color: var(--text-muted); font-size: 0.85rem; }
.facts dd { margin: 0; font-weight: 600; overflow-wrap: anywhere; }
.table-wrap { overflow-x: auto; border: 1px solid var(--border); border-radius: var(--radius-md); }
.table { width: 100%; border-collapse: collapse; }
th, td { text-align: left; padding: var(--space-3) var(--space-4); border-bottom: 1px solid var(--border); }
th { color: var(--text-muted); font-size: 0.85rem; }
tbody tr:last-child td { border-bottom: 0; }
.num { text-align: right; font-variant-numeric: tabular-nums; }
.error { margin: 0; color: var(--danger); }
</style>
