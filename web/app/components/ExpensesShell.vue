<script setup lang="ts">
import type { SpaceDetail } from '~/utils/spaces'

defineSlots<{ default(props: { space: SpaceDetail, spaceId: string }): unknown }>()

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const { space, loading, notFound, failed, reload } = useSpace(id)

const enabled = computed(() => !!space.value?.modules.find((module) => module.key === 'expenses' && module.enabled))
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <BaseCard v-if="space && !enabled" data-testid="module-disabled">
      <EmptyState :title="t('spaces.moduleDisabledTitle')" :hint="t('spaces.moduleDisabledHint')">
        <NuxtLink :to="`/spaces/${id}`">{{ t('spaces.overview') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <slot v-else-if="space" :space="space" :space-id="id" />
  </SpaceShell>
</template>
