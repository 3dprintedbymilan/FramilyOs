<script setup lang="ts">
import { isArchivedSpace } from '~/utils/couple'
import type { SpaceDetail } from '~/utils/spaces'

defineSlots<{ default(props: { space: SpaceDetail, spaceId: string, archived: boolean }): unknown }>()
defineProps<{ heading: string }>()

const { t } = useI18n()
</script>

<template>
  <ModuleShell v-slot="{ space, spaceId }" module="couple">
    <BaseCard v-if="space.type !== 'Couple'" data-testid="couple-not-available">
      <EmptyState :title="t('couple.notCoupleTitle')" :hint="t('couple.notCoupleHint')">
        <NuxtLink :to="`/spaces/${spaceId}`">{{ t('spaces.overview') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <div v-else class="couple">
      <CoupleNav :space-id="spaceId" />
      <section v-if="isArchivedSpace(space)" class="archived" role="status" data-testid="archived-banner">
        <h2 class="archived__title">{{ t('couple.archived.title') }}</h2>
        <p>{{ t('couple.archived.body') }}</p>
        <div class="archived__actions">
          <a class="archived__link" href="/api/accounts/me/export" download="framily-export.json" data-testid="archived-export">{{ t('couple.archived.export') }}</a>
          <NuxtLink class="archived__link" :to="`/spaces/${spaceId}/settings`" data-testid="archived-delete">{{ t('couple.archived.delete') }}</NuxtLink>
        </div>
      </section>
      <h2 class="couple__heading">{{ heading }}</h2>
      <slot :space="space" :space-id="spaceId" :archived="isArchivedSpace(space)" />
    </div>
  </ModuleShell>
</template>

<style scoped>
.couple { display: grid; gap: var(--space-4); }
.couple__heading { margin: 0; }
.archived { display: grid; gap: var(--space-2); padding: var(--space-4); border: 1px solid var(--warning, var(--border)); border-radius: var(--radius-lg); background: var(--surface-2); }
.archived__title { margin: 0; font-size: 1.05rem; }
.archived p { margin: 0; }
.archived__actions { display: flex; flex-wrap: wrap; gap: var(--space-3); }
.archived__link { display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--space-4); border: 1px solid var(--border); border-radius: var(--radius-md); color: var(--text); background: var(--surface); text-decoration: none; font-weight: 600; }
</style>
