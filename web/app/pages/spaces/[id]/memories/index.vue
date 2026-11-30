<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const { space, loading, notFound, failed, reload } = useSpace(id)

const enabled = computed(() => !!space.value?.modules.find((module) => module.key === 'memories' && module.enabled))
const tab = computed<'timeline' | 'albums'>(() => (route.query.tab === 'albums' ? 'albums' : 'timeline'))
const uploading = ref(false)
const timeline = ref<{ reload: () => Promise<void> } | null>(null)
useHead({ title: t('nav.memories') })

function onFinished() {
  void timeline.value?.reload()
}
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <BaseCard v-if="space && !enabled" data-testid="module-disabled">
      <EmptyState :title="t('spaces.moduleDisabledTitle')" :hint="t('spaces.moduleDisabledHint')">
        <NuxtLink :to="`/spaces/${id}`">{{ t('spaces.overview') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <template v-else-if="space">
      <div class="head">
        <h2>{{ t('nav.memories') }}</h2>
        <BaseButton data-testid="add-memories" @click="uploading = true">{{ t('memories.add') }}</BaseButton>
      </div>
      <nav :aria-label="t('memories.tabs.label')" class="tabs">
        <NuxtLink :to="`/spaces/${id}/memories`" :aria-current="tab === 'timeline' ? 'page' : undefined" :class="{ 'is-active': tab === 'timeline' }" data-testid="tab-timeline">{{ t('memories.tabs.timeline') }}</NuxtLink>
        <NuxtLink :to="`/spaces/${id}/memories?tab=albums`" :aria-current="tab === 'albums' ? 'page' : undefined" :class="{ 'is-active': tab === 'albums' }" data-testid="tab-albums">{{ t('memories.tabs.albums') }}</NuxtLink>
      </nav>
      <MemoryTimeline v-if="tab === 'timeline'" ref="timeline" :space-id="id" />
      <AlbumList v-else :space-id="id" />
      <MemoryUploader v-model="uploading" :space-id="id" @finished="onFinished" />
    </template>
  </SpaceShell>
</template>

<style scoped>
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
.tabs { display: flex; gap: var(--space-2); }
.tabs a {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  color: var(--text-muted);
  text-decoration: none;
}
.tabs a.is-active { color: var(--accent); background: var(--surface-2); font-weight: 700; }
</style>
