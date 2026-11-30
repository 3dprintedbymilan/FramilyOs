<script setup lang="ts">
import type { EventItem } from '~/utils/events'

const props = defineProps<{ spaceId: string, enabled: boolean }>()

const { t } = useI18n()
const eventsApi = useEventsApi(props.spaceId)

const events = ref<EventItem[]>([])
const loading = ref(props.enabled)
const failed = ref(false)

async function load() {
  if (!props.enabled) return
  loading.value = true
  failed.value = false
  try {
    events.value = (await eventsApi.list({ limit: 3 })).items.slice(0, 3)
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

onMounted(() => {
  void load()
})
</script>

<template>
  <BaseCard data-testid="upcoming-widget">
    <h2>{{ t('spaces.upcomingTitle') }}</h2>
    <p v-if="!enabled || (!loading && !failed && !events.length)" class="muted">{{ t('spaces.upcomingEmpty') }}</p>
    <LoadingState v-else-if="loading" />
    <p v-else-if="failed" class="muted" role="alert">
      {{ t('events.widget.loadFailed') }}
      <button type="button" class="retry" @click="load">{{ t('states.retry') }}</button>
    </p>
    <template v-else>
      <ul class="list">
        <li v-for="event in events" :key="event.id"><EventCard :event="event" /></li>
      </ul>
    </template>
    <NuxtLink v-if="enabled" :to="`/spaces/${spaceId}/events`" class="tap-link" data-testid="see-all-events">{{ t('events.widget.seeAll') }}</NuxtLink>
  </BaseCard>
</template>

<style scoped>
h2 { font-size: 1.05rem; }
.muted { margin: 0; color: var(--text-muted); }
.list { list-style: none; margin: 0 0 var(--space-2); padding: 0; display: grid; gap: var(--space-3); }
.retry { min-height: 44px; padding: 0 var(--space-3); background: none; border: 0; color: var(--accent); font: inherit; text-decoration: underline; cursor: pointer; }
</style>
