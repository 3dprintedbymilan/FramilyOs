<script setup lang="ts">
import { enabledModuleKeys } from '~/utils/spaces'

const route = useRoute()
const { t } = useI18n()
const id = String(route.params.id)
const { space, loading, notFound, failed, reload } = useSpace(id)
useHead({ title: computed(() => space.value?.name ?? t('nav.spaces')) })

const modules = computed(() => (space.value ? enabledModuleKeys(space.value.modules) : []))
</script>

<template>
  <SpaceShell :space="space" :loading="loading" :not-found="notFound" :failed="failed" @retry="reload">
    <template v-if="space">
      <p v-if="space.description" class="description">{{ space.description }}</p>

      <BaseCard>
        <h2>{{ t('spaces.modulesTitle') }}</h2>
        <p v-if="!modules.length" class="muted">{{ t('spaces.noModules') }}</p>
        <ul v-else class="tiles" data-testid="module-tiles">
          <li v-for="key in modules" :key="key">
            <NuxtLink :to="`/spaces/${id}/${key}`" class="tile" data-testid="module-tile">{{ t(`nav.${key}`) }}</NuxtLink>
          </li>
          <li v-if="modules.includes('calendar')">
            <NuxtLink :to="`/spaces/${id}/dates`" class="tile" data-testid="dates-tile">{{ t('calendar.dates.title') }}</NuxtLink>
          </li>
        </ul>
      </BaseCard>

      <div class="columns">
        <BaseCard>
          <h2>{{ t('spaces.membersTitle') }}</h2>
          <p data-testid="member-count">{{ t('spaces.memberCount', space.memberCount) }}</p>
          <NuxtLink :to="`/spaces/${id}/members`" class="tap-link">{{ t('spaces.manageMembers') }}</NuxtLink>
        </BaseCard>
        <SpaceHighlights :space-id="id" :enabled="modules.includes('memories')" class="highlights" />
        <SpaceUpcomingEvents :space-id="id" :enabled="modules.includes('events')" class="upcoming" />
        <SpaceBirthdayStrip :space-id="id" :enabled="modules.includes('calendar')" class="upcoming" />
      </div>
      <p><NuxtLink :to="`/spaces/${id}/settings`" class="tap-link">{{ t('spaces.settings.title') }}</NuxtLink></p>
    </template>
  </SpaceShell>
</template>

<style scoped>
.description { margin: 0; color: var(--text-muted); overflow-wrap: anywhere; }
.muted { color: var(--text-muted); margin: 0; }
.tiles { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); grid-template-columns: repeat(auto-fill, minmax(140px, 1fr)); }
.tile {
  display: flex;
  align-items: center;
  justify-content: center;
  min-height: 72px;
  padding: var(--space-3);
  background: var(--surface-2);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
  color: var(--text);
  font-weight: 600;
  text-decoration: none;
}
@media (hover: hover) {
  .tile:hover { border-color: var(--accent); }
}
.columns { display: grid; gap: var(--space-4); grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); }
.columns h2 { font-size: 1.05rem; }
.upcoming, .highlights { grid-column: 1 / -1; }
@media (min-width: 900px) {
  .upcoming { grid-column: span 2; }
}
.columns p { margin-top: 0; }
</style>
