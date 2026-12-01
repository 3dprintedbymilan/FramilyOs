<script setup lang="ts">
const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const id = String(route.params.id)
useHead({ title: t('nav.polls') })

const tabs = ['open', 'closed'] as const
type Tab = (typeof tabs)[number]
const tab = computed<Tab>(() => (route.query.tab === 'closed' ? 'closed' : 'open'))

function select(next: Tab) {
  void router.replace({ query: next === 'open' ? {} : { tab: next } })
}

function onKeydown(event: KeyboardEvent) {
  const move = event.key === 'ArrowRight' ? 1 : event.key === 'ArrowLeft' ? -1 : 0
  if (!move) return
  event.preventDefault()
  const next = tabs[(tabs.indexOf(tab.value) + move + tabs.length) % tabs.length]!
  select(next)
  void nextTick(() => document.getElementById(`tab-${next}`)?.focus())
}
</script>

<template>
  <ModuleShell module="polls">
    <div class="head">
      <h2>{{ t('nav.polls') }}</h2>
      <NuxtLink :to="`/spaces/${id}/polls/new`" class="new" data-testid="new-poll">{{ t('polls.new') }}</NuxtLink>
    </div>

    <div class="tabs" role="tablist" :aria-label="t('polls.tabsLabel')" @keydown="onKeydown">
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
        {{ t(`polls.tabs.${option}`) }}
      </button>
    </div>

    <div :id="`panel-${tab}`" role="tabpanel" :aria-labelledby="`tab-${tab}`">
      <PollList :key="tab" :space-id="id" :status="tab" />
    </div>
  </ModuleShell>
</template>

<style scoped>
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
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
