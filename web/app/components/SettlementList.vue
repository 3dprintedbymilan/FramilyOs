<script setup lang="ts">
import type { Settlement } from '~/utils/expenses'

const props = defineProps<{ spaceId: string }>()
const emit = defineEmits<{ changed: [] }>()

const { t, who, money, day } = useExpenseText()
const expensesApi = useExpensesApi(props.spaceId)
const list = usePagedList<Settlement>((cursor) => expensesApi.settlements(cursor), (item) => item.id)

const target = ref<Settlement | null>(null)
const confirmOpen = ref(false)
const deleting = ref(false)
const deleteFailed = ref(false)

onMounted(() => {
  void list.load()
})

function ask(settlement: Settlement) {
  target.value = settlement
  deleteFailed.value = false
  confirmOpen.value = true
}

async function confirmDelete() {
  const settlement = target.value
  if (!settlement || deleting.value) return
  deleting.value = true
  deleteFailed.value = false
  try {
    await expensesApi.removeSettlement(settlement.id)
    list.remove(settlement.id)
    confirmOpen.value = false
    emit('changed')
  }
  catch (caught) {
    if (toApiError(caught).status === 404) {
      list.remove(settlement.id)
      confirmOpen.value = false
    }
    else deleteFailed.value = true
  }
  finally {
    deleting.value = false
  }
}
</script>

<template>
  <div class="list">
    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length" data-testid="settlements-empty">
      <EmptyState :title="t('expenses.settlement.emptyTitle')" :hint="t('expenses.settlement.emptyHint')" />
    </BaseCard>
    <template v-else>
      <ul class="rows" data-testid="settlement-list">
        <li v-for="settlement in list.items.value" :key="settlement.id" class="row" data-testid="settlement-row">
          <div class="row__main">
            <span class="row__title" data-testid="settlement-text">
              {{ t('expenses.settlement.paid', { from: who(settlement.from), to: who(settlement.to) }) }}
            </span>
            <span class="row__meta">{{ day(settlement.date) }}<template v-if="settlement.note"> · {{ settlement.note }}</template></span>
          </div>
          <span class="row__amount" data-testid="settlement-amount">{{ money(settlement.amountMinor, settlement.currency) }}</span>
          <BaseButton
            v-if="settlement.canManage"
            variant="ghost"
            class="row__delete"
            data-testid="delete-settlement"
            :aria-label="t('expenses.settlement.deleteLabel', { text: t('expenses.settlement.paid', { from: who(settlement.from), to: who(settlement.to) }) })"
            @click="ask(settlement)"
          >
            {{ t('expenses.delete') }}
          </BaseButton>
        </li>
      </ul>
      <div v-if="list.hasMore.value" class="more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t('expenses.loadingMore') : t('expenses.loadMore') }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="more__error" role="alert">{{ t('expenses.loadMoreFailed') }}</p>
      </div>
    </template>

    <BaseDialog v-model="confirmOpen" :title="t('expenses.settlement.deleteTitle')">
      <p>{{ t('expenses.settlement.deleteHint') }}</p>
      <p v-if="deleteFailed" class="more__error" role="alert" data-testid="delete-failed">{{ t('expenses.deleteFailed') }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="cancel-delete" @click="confirmOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="deleting" data-testid="confirm-delete" @click="confirmDelete">{{ t('expenses.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.list { display: grid; gap: var(--space-4); }
.rows { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-3);
  padding: var(--space-3) var(--space-4);
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
}
.row__main { display: grid; gap: 2px; flex: 1 1 12rem; min-width: 0; }
.row__title { font-weight: 700; overflow-wrap: anywhere; }
.row__meta { color: var(--text-muted); font-size: 0.875rem; overflow-wrap: anywhere; }
.row__amount { font-weight: 700; font-variant-numeric: tabular-nums; }
.row__delete { color: var(--danger); }
.more { display: grid; justify-items: center; gap: var(--space-2); }
.more__error { margin: 0; color: var(--danger); }
</style>
