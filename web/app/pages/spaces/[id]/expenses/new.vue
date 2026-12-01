<script setup lang="ts">
import type { Expense } from '~/utils/expenses'

const { t } = useI18n()
const router = useRouter()
useHead({ title: t('expenses.form.createTitle') })

function onSaved(expense: Expense) {
  void router.push(`/spaces/${expense.spaceId}/expenses/${expense.id}`)
}
</script>

<template>
  <ExpensesShell v-slot="{ spaceId }">
    <NuxtLink :to="`/spaces/${spaceId}/expenses`" class="back tap-link">{{ t('expenses.detail.backToList') }}</NuxtLink>
    <h2>{{ t('expenses.form.createTitle') }}</h2>
    <ExpenseForm :space-id="spaceId" @saved="onSaved" />
  </ExpensesShell>
</template>
