<script setup lang="ts">
import type { SpaceSummary } from '~/utils/spaces'

defineProps<{ space: SpaceSummary }>()
const { t } = useI18n()
</script>

<template>
  <NuxtLink :to="`/spaces/${space.id}`" class="space-card" data-testid="space-card">
    <span class="space-card__name">{{ space.name }}</span>
    <span class="space-card__meta">
      <StatusBadge>{{ t(`spaces.types.${space.type}.name`) }}</StatusBadge>
      <span>{{ t('spaces.memberCount', space.memberCount) }}</span>
    </span>
    <span class="space-card__avatars" aria-hidden="false">
      <MemberAvatar v-for="member in space.memberPreview.slice(0, 3)" :key="member.userId" :name="member.displayName" />
    </span>
  </NuxtLink>
</template>

<style scoped>
.space-card {
  display: grid;
  gap: var(--space-3);
  padding: var(--space-4);
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  box-shadow: var(--shadow);
  color: var(--text);
  text-decoration: none;
}
@media (hover: hover) {
  .space-card:hover { border-color: var(--accent); }
}
.space-card__name { font-weight: 700; font-size: 1.1rem; overflow-wrap: anywhere; }
.space-card__meta { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-2); color: var(--text-muted); font-size: 0.9rem; }
.space-card__avatars { display: flex; }
.space-card__avatars > * + * { margin-left: -8px; }
</style>
