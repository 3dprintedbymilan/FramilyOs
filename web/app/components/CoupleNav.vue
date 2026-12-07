<script setup lang="ts">
const props = defineProps<{ spaceId: string }>()
const { t } = useI18n()
const links = computed(() => [
  { to: `/spaces/${props.spaceId}/couple`, label: t('couple.nav.overview'), exact: true },
  { to: `/spaces/${props.spaceId}/couple/timeline`, label: t('couple.nav.timeline'), exact: false },
  { to: `/spaces/${props.spaceId}/couple/notes`, label: t('couple.nav.notes'), exact: false },
  { to: `/spaces/${props.spaceId}/couple/date-nights`, label: t('couple.nav.dateNights'), exact: false },
  { to: `/spaces/${props.spaceId}/couple/settings`, label: t('couple.nav.settings'), exact: false },
])
</script>

<template>
  <nav :aria-label="t('couple.nav.label')" class="subnav" data-testid="couple-nav">
    <NuxtLink v-for="link in links" :key="link.to" :to="link.to" :exact-active-class="link.exact ? 'is-active' : undefined" :active-class="link.exact ? undefined : 'is-active'">{{ link.label }}</NuxtLink>
  </nav>
</template>

<style scoped>
.subnav { display: flex; gap: var(--space-2); overflow-x: auto; padding-bottom: var(--space-1); }
.subnav a {
  display: inline-flex;
  align-items: center;
  flex: none;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: 999px;
  border: 1px solid var(--border);
  color: var(--text-muted);
  text-decoration: none;
}
.subnav a.is-active { background: var(--accent); color: var(--accent-contrast); border-color: var(--accent); font-weight: 700; }
</style>
