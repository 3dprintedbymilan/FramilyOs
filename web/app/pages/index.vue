<script setup lang="ts">
import type { SpaceSummary } from '~/utils/spaces'

const { t } = useI18n()
useHead({ title: t('nav.home') })

const api = useApi()
const { user } = useAuth()

const tabs = ['spaces', 'updates', 'notifications'] as const
type Tab = (typeof tabs)[number]
const active = ref<Tab>('spaces')

const spaces = ref<SpaceSummary[]>([])
const loading = ref(true)
const failed = ref(false)

async function load() {
  loading.value = true
  failed.value = false
  try {
    spaces.value = await api.get<SpaceSummary[]>('/api/spaces')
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

function onTabKey(event: KeyboardEvent) {
  const index = tabs.indexOf(active.value)
  let next = index
  if (event.key === 'ArrowRight') next = (index + 1) % tabs.length
  else if (event.key === 'ArrowLeft') next = (index - 1 + tabs.length) % tabs.length
  else return
  event.preventDefault()
  active.value = tabs[next]!
  void nextTick(() => document.getElementById(`home-tab-${tabs[next]}`)?.focus())
}
</script>

<template>
  <div class="home">
    <header class="home__header">
      <h1>{{ user ? t('home.greeting', { name: user.displayName }) : t('home.greetingAnonymous') }}</h1>
      <NuxtLink to="/spaces/new" class="create" data-testid="create-space">{{ t('spaces.create') }}</NuxtLink>
    </header>

    <div class="tabs" role="tablist" :aria-label="t('home.tabsLabel')" @keydown="onTabKey">
      <button
        v-for="tab in tabs"
        :id="`home-tab-${tab}`"
        :key="tab"
        type="button"
        role="tab"
        class="tab"
        :aria-selected="active === tab"
        :aria-controls="`home-panel-${tab}`"
        :tabindex="active === tab ? 0 : -1"
        @click="active = tab"
      >
        {{ t(`home.tabs.${tab}`) }}
      </button>
    </div>

    <section :id="`home-panel-${active}`" role="tabpanel" :aria-labelledby="`home-tab-${active}`" class="panel">
      <template v-if="active === 'spaces'">
        <LoadingState v-if="loading" />
        <BaseCard v-else-if="failed"><ErrorState @retry="load" /></BaseCard>
        <BaseCard v-else-if="!spaces.length">
          <EmptyState :title="t('home.emptyTitle')" :hint="t('home.emptyHint')">
            <NuxtLink to="/spaces/new" class="create">{{ t('spaces.create') }}</NuxtLink>
          </EmptyState>
        </BaseCard>
        <ul v-else class="grid">
          <li v-for="space in spaces" :key="space.id"><SpaceCard :space="space" /></li>
        </ul>
      </template>
      <BaseCard v-else-if="active === 'updates'">
        <EmptyState :title="t('home.updatesEmptyTitle')" :hint="t('home.updatesEmptyHint')" />
      </BaseCard>
      <BaseCard v-else>
        <EmptyState :title="t('home.notificationsEmptyTitle')" :hint="t('home.notificationsEmptyHint')" />
      </BaseCard>
    </section>
  </div>
</template>

<style scoped>
.home { display: grid; gap: var(--space-4); }
.home__header { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.home__header h1 { margin: 0; overflow-wrap: anywhere; }
.create {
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
.tabs { display: flex; gap: var(--space-2); border-bottom: 1px solid var(--border); overflow-x: auto; }
.tab {
  min-height: 44px;
  padding: 0 var(--space-4);
  background: none;
  border: 0;
  border-bottom: 3px solid transparent;
  color: var(--text-muted);
  font: inherit;
  cursor: pointer;
  white-space: nowrap;
}
.tab[aria-selected='true'] { color: var(--accent); border-bottom-color: var(--accent); font-weight: 700; }
.grid { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); grid-template-columns: repeat(auto-fill, minmax(240px, 1fr)); }
</style>
