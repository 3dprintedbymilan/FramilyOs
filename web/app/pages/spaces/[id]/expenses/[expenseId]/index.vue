<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
const expenseId = String(route.params.expenseId)
useHead({ title: t('expenses.detail.title') })
</script>

<template>
  <ExpensesShell v-slot="{ spaceId }">
    <ExpenseDetail :space-id="spaceId" :expense-id="expenseId" />
  </ExpensesShell>
</template>
