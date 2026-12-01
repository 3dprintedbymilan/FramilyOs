<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
const expenseId = String(route.params.expenseId)
useHead({ title: t('expenses.form.editTitle') })
</script>

<template>
  <ExpensesShell v-slot="{ spaceId }">
    <ExpenseEditor :space-id="spaceId" :expense-id="expenseId" />
  </ExpensesShell>
</template>
