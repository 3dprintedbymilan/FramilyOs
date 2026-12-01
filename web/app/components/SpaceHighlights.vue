<script setup lang="ts">
import type { Media } from '~/utils/memories'

const props = defineProps<{ spaceId: string, enabled: boolean }>()
const { t } = useI18n()
const locale = useDateLocale()
const api = useMemoriesApi(props.spaceId)

const items = ref<Media[]>([])
const loading = ref(props.enabled)

onMounted(async () => {
  if (!props.enabled) return
  try {
    items.value = (await api.highlights()).slice(0, 6)
  }
  catch {
    items.value = []
  }
  finally {
    loading.value = false
  }
})
</script>

<template>
  <BaseCard class="highlights" data-testid="highlights">
    <h2>{{ t('spaces.highlightsTitle') }}</h2>
    <LoadingState v-if="loading" />
    <p v-else-if="!items.length" class="muted" data-testid="highlights-empty">{{ t('spaces.highlightsEmpty') }}</p>
    <ul v-else class="strip" :aria-label="t('memories.highlights.label')" data-testid="highlights-strip" tabindex="0">
      <li v-for="media in items" :key="media.id" class="strip__item">
        <NuxtLink
          :to="`/spaces/${spaceId}/memories`"
          class="strip__link"
          data-testid="highlight"
          :aria-label="t('memories.highlights.item', { date: formatTakenAt(media.takenAt, locale) })"
        >
          <img
            :src="thumbnailSource(media) ?? media.url"
            :alt="media.caption ?? ''"
            :width="media.width ?? undefined"
            :height="media.height ?? undefined"
            loading="lazy"
            decoding="async"
          >
        </NuxtLink>
      </li>
    </ul>
    <NuxtLink v-if="enabled && !loading && items.length" :to="`/spaces/${spaceId}/memories`" class="tap-link" data-testid="highlights-all">{{ t('memories.highlights.seeAll') }}</NuxtLink>
  </BaseCard>
</template>

<style scoped>
h2 { font-size: 1.05rem; }
.muted { margin: 0; color: var(--text-muted); }
.highlights { min-width: 0; }
.strip {
  list-style: none;
  margin: 0 calc(var(--space-5) * -1) var(--space-2);
  padding: 0 var(--space-5);
  display: flex;
  gap: var(--space-3);
  overflow-x: auto;
  scroll-snap-type: x proximity;
  scroll-padding-inline: var(--space-5);
  overscroll-behavior-x: contain;
  -webkit-overflow-scrolling: touch;
}
.strip__item { flex: none; scroll-snap-align: start; }
.strip__link { display: block; min-height: 44px; min-width: 44px; border-radius: var(--radius-sm); overflow: hidden; background: var(--surface-2); }
.strip__link img {
  display: block;
  height: 160px;
  width: auto;
  max-width: 78vw;
  object-fit: contain;
}
</style>
