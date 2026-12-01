<script setup lang="ts">
import type { BalancesResponse, Balance, SettlementPrefill, Transfer } from '~/utils/expenses'

const props = defineProps<{ spaceId: string }>()
const emit = defineEmits<{ settle: [prefill: SettlementPrefill | null] }>()

const { t, who, isMe, name, money } = useExpenseText()
const expensesApi = useExpensesApi(props.spaceId)

const data = ref<BalancesResponse | null>(null)
const loading = ref(true)
const failed = ref(false)

async function load() {
  loading.value = true
  failed.value = false
  try {
    data.value = await expensesApi.balances()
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

const sections = computed(() => (data.value?.currencies ?? []).map((entry) => ({
  currency: entry.currency,
  balances: sortBalances(entry.balances),
  settleUp: entry.settleUp,
  mine: data.value?.me.find((item) => item.currency === entry.currency)?.netMinor ?? 0,
})))

function netText(balance: Balance, currency: string): string {
  const amount = money(Math.abs(balance.netMinor), currency)
  const me = isMe(balance.user)
  switch (netKind(balance.netMinor)) {
    case 'owed': return me ? t('expenses.balances.owedMe', { amount }) : t('expenses.balances.owedOther', { name: name(balance.user), amount })
    case 'owes': return me ? t('expenses.balances.owesMe', { amount }) : t('expenses.balances.owesOther', { name: name(balance.user), amount })
    default: return me ? t('expenses.balances.settledMe') : t('expenses.balances.settledOther', { name: name(balance.user) })
  }
}

function mineText(net: number, currency: string): string {
  const amount = money(Math.abs(net), currency)
  const kind = netKind(net)
  return kind === 'owed' ? t('expenses.balances.mineOwed', { amount }) : kind === 'owes' ? t('expenses.balances.mineOwes', { amount }) : t('expenses.balances.mineSettled')
}

function transferText(transfer: Transfer, currency: string): string {
  return t('expenses.balances.transfer', { from: who(transfer.from), to: who(transfer.to), amount: money(transfer.amountMinor, currency) })
}

function settle(transfer: Transfer, currency: string) {
  emit('settle', { from: transfer.from.userId, to: transfer.to.userId, amountMinor: transfer.amountMinor, currency })
}
</script>

<template>
  <div class="balances">
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed || !data"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!sections.length" data-testid="balances-empty">
      <EmptyState :title="t('expenses.balances.emptyTitle')" :hint="t('expenses.balances.emptyHint')" />
    </BaseCard>
    <template v-else>
      <BaseCard v-for="section in sections" :key="section.currency" class="currency" :data-testid="`balance-currency-${section.currency}`">
        <h3>{{ section.currency }}</h3>
        <p
          class="mine"
          :class="`mine--${netKind(section.mine)}`"
          :data-testid="`my-net-${section.currency}`"
        >
          <span class="mine__icon" aria-hidden="true">{{ section.mine > 0 ? '+' : section.mine < 0 ? '−' : '=' }}</span>
          <span>{{ mineText(section.mine, section.currency) }}</span>
        </p>
        <ul class="people" :aria-label="t('expenses.balances.peopleLabel', { currency: section.currency })">
          <li v-for="(balance, index) in section.balances" :key="balance.user.userId ?? `former-${index}`" class="person" :class="{ 'person--me': isMe(balance.user) }" data-testid="balance-row">
            <MemberAvatar :name="name(balance.user)" />
            <span class="person__name">{{ who(balance.user) }}</span>
            <span class="person__net" :class="`person__net--${netKind(balance.netMinor)}`">{{ netText(balance, section.currency) }}</span>
          </li>
        </ul>
        <div class="settle">
          <h4>{{ t('expenses.balances.settleUpTitle') }}</h4>
          <p v-if="!section.settleUp.length" class="muted" data-testid="settled-up">{{ t('expenses.balances.allSettled') }}</p>
          <ul v-else class="transfers">
            <li v-for="(transfer, index) in section.settleUp" :key="index" class="transfer" data-testid="suggestion">
              <span class="transfer__text">{{ transferText(transfer, section.currency) }}</span>
              <BaseButton
                variant="secondary"
                :disabled="isFormer(transfer.from) || isFormer(transfer.to)"
                data-testid="record-suggestion"
                :aria-label="t('expenses.balances.recordFor', { text: transferText(transfer, section.currency) })"
                @click="settle(transfer, section.currency)"
              >
                {{ t('expenses.balances.recordPayment') }}
              </BaseButton>
            </li>
          </ul>
        </div>
      </BaseCard>
    </template>
  </div>
</template>

<style scoped>
.balances { display: grid; gap: var(--space-4); }
.currency h3 { margin: 0 0 var(--space-3); letter-spacing: 0.04em; }
.currency h4 { margin: var(--space-4) 0 var(--space-2); font-size: 1rem; }
.mine {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  margin: 0 0 var(--space-4);
  padding: var(--space-3) var(--space-4);
  border-radius: var(--radius-md);
  border: 2px solid var(--border);
  background: var(--surface-2);
  font-weight: 700;
}
.mine__icon { display: inline-flex; align-items: center; justify-content: center; width: 28px; height: 28px; border-radius: 50%; border: 2px solid currentcolor; flex: none; }
.mine--owed { color: var(--success); border-color: var(--success); }
.mine--owes { color: var(--danger); border-color: var(--danger); }
.people, .transfers { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-2); }
.person { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; flex-wrap: wrap; }
.person--me .person__name { font-weight: 700; }
.person__name { min-width: 0; overflow-wrap: anywhere; flex: 1 1 6rem; }
.person__net { font-variant-numeric: tabular-nums; color: var(--text-muted); }
.person__net--owed { color: var(--success); }
.person__net--owes { color: var(--danger); }
.muted { margin: 0; color: var(--text-muted); }
.transfer { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); padding: var(--space-2) 0; }
.transfer__text { flex: 1 1 12rem; min-width: 0; overflow-wrap: anywhere; }
</style>
