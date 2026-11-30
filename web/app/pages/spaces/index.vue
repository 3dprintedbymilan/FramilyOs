<script setup lang="ts">
import type { SpaceSummary } from '~/utils/spaces'

const { t } = useI18n()
useHead({ title: t('nav.spaces') })

const api = useApi()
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
</script>

<template>
  <div class="page">
    <header class="page__header">
      <h1>{{ t('nav.spaces') }}</h1>
      <NuxtLink to="/spaces/new" class="create" data-testid="create-space">{{ t('spaces.create') }}</NuxtLink>
    </header>
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!spaces.length">
      <EmptyState :title="t('home.emptyTitle')" :hint="t('home.emptyHint')" />
    </BaseCard>
    <ul v-else class="grid">
      <li v-for="space in spaces" :key="space.id"><SpaceCard :space="space" /></li>
    </ul>
  </div>
</template>

<style scoped>
.page { display: grid; gap: var(--space-4); }
.page__header { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.page__header h1 { margin: 0; }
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
.grid { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-4); grid-template-columns: repeat(auto-fill, minmax(240px, 1fr)); }
</style>
