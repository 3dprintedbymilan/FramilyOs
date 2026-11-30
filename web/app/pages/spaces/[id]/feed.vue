<script setup lang="ts">
const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const { space, loading, notFound, failed, reload } = useSpace(id)

const enabled = computed(() => !!space.value?.modules.find((module) => module.key === 'feed' && module.enabled))
useHead({ title: t('nav.feed') })
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <BaseCard v-if="space && !enabled" data-testid="module-disabled">
      <EmptyState :title="t('spaces.moduleDisabledTitle')" :hint="t('spaces.moduleDisabledHint')">
        <NuxtLink :to="`/spaces/${id}`">{{ t('spaces.overview') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <template v-else-if="space">
      <h2>{{ t('nav.feed') }}</h2>
      <FeedTimeline :space-id="id" :role="space.myRole" />
    </template>
  </SpaceShell>
</template>
