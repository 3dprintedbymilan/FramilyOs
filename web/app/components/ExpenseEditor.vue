<script setup lang="ts">
import type { Expense } from '~/utils/expenses'

const props = defineProps<{ spaceId: string, expenseId: string }>()

const router = useRouter()
const { t } = useI18n()
const expensesApi = useExpensesApi(props.spaceId)

const expense = ref<Expense | null>(null)
const loading = ref(true)
const notFound = ref(false)
const failed = ref(false)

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

function onSaved(saved: Expense) {
  void router.push(`/spaces/${saved.spaceId}/expenses/${saved.id}`)
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="editor">
    <NuxtLink :to="`/spaces/${spaceId}/expenses/${expenseId}`" class="tap-link">{{ t('expenses.detail.back') }}</NuxtLink>
    <h2>{{ t('expenses.form.editTitle') }}</h2>
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="expense-not-found">
      <EmptyState :title="t('expenses.detail.notFoundTitle')" :hint="t('expenses.detail.notFoundHint')">
        <NuxtLink :to="`/spaces/${spaceId}/expenses`">{{ t('expenses.detail.backToList') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <BaseCard v-else-if="failed || !expense"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!expense.canManage" data-testid="expense-forbidden"><EmptyState :title="t('expenses.form.forbidden')" /></BaseCard>
    <BaseCard v-else-if="hasFormerPeople(expense)" data-testid="expense-locked">
      <EmptyState :title="t('expenses.form.lockedTitle')" :hint="t('expenses.form.lockedHint')" />
    </BaseCard>
    <ExpenseForm v-else :space-id="spaceId" :expense="expense" @saved="onSaved" />
  </div>
</template>

<style scoped>
.editor { display: grid; gap: var(--space-3); }
.editor h2 { margin: 0; }
</style>
