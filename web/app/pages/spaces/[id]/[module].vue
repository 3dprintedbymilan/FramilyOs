<script setup lang="ts">
import { isModuleKey } from '~/utils/spaces'

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const key = String(route.params.module)
const { space, loading, notFound, failed, reload } = useSpace(id)

const known = isModuleKey(key)
const enabled = computed(() => !!space.value?.modules.find((module) => module.key === key && module.enabled))
useHead({ title: known ? t(`nav.${key}`) : t('spaces.notFoundTitle') })
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound || (!!space && !known)" :failed="failed" @retry="reload">
    <BaseCard v-if="space && !enabled" data-testid="module-disabled">
      <EmptyState :title="t('spaces.moduleDisabledTitle')" :hint="t('spaces.moduleDisabledHint')">
        <NuxtLink :to="`/spaces/${id}`">{{ t('spaces.overview') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <template v-else-if="space">
      <h2>{{ t(`nav.${key}`) }}</h2>
      <BaseCard>
        <EmptyState :title="t('states.comingSoonTitle')" :hint="t('states.comingSoonHint')" />
      </BaseCard>
    </template>
  </SpaceShell>
</template>
