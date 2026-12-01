<script setup lang="ts">
import type { SpaceDetail } from '~/utils/spaces'

defineProps<{
  space: SpaceDetail | null
  loading: boolean
  notFound: boolean
  failed: boolean
}>()
defineEmits<{ retry: [] }>()

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
</script>

<template>
  <div class="space-shell">
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="space-not-found">
      <EmptyState :title="t('spaces.notFoundTitle')" :hint="t('spaces.notFoundHint')">
        <NuxtLink to="/spaces">{{ t('spaces.backToSpaces') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <BaseCard v-else-if="failed || !space">
      <ErrorState @retry="$emit('retry')" />
    </BaseCard>
    <template v-else>
      <header class="space-shell__header">
        <NuxtLink to="/spaces" class="back">{{ t('spaces.backToSpaces') }}</NuxtLink>
        <h1>{{ space.name }}</h1>
        <p class="meta">
          <StatusBadge>{{ t(`spaces.types.${space.type}.name`) }}</StatusBadge>
          <StatusBadge tone="success">{{ t(`spaces.roles.${space.myRole}`) }}</StatusBadge>
        </p>
        <nav :aria-label="t('spaces.sectionNav')" class="tabs">
          <NuxtLink :to="`/spaces/${id}`" exact-active-class="is-active">{{ t('spaces.overview') }}</NuxtLink>
          <NuxtLink :to="`/spaces/${id}/members`" active-class="is-active">{{ t('spaces.members.title') }}</NuxtLink>
          <NuxtLink :to="`/spaces/${id}/settings`" active-class="is-active">{{ t('spaces.settings.title') }}</NuxtLink>
        </nav>
      </header>
      <slot />
    </template>
  </div>
</template>

<style scoped>
.space-shell { display: grid; gap: var(--space-5); }
.back { display: inline-flex; align-items: center; min-height: 44px; justify-self: start; color: var(--text-muted); font-size: 0.9rem; }
.meta { display: flex; gap: var(--space-2); margin: 0; }
.tabs { display: flex; flex-wrap: wrap; gap: var(--space-2); margin-top: var(--space-4); }
.tabs a {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  color: var(--text-muted);
  text-decoration: none;
  border: 1px solid var(--border);
}
.tabs a.is-active { color: var(--accent); background: var(--surface-2); font-weight: 700; }
</style>
