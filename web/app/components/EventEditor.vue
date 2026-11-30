<script setup lang="ts">
import type { EventItem } from '~/utils/events'

const props = defineProps<{ spaceId: string, eventId: string }>()

const router = useRouter()
const { t } = useI18n()
const eventsApi = useEventsApi(props.spaceId)

const event = ref<EventItem | null>(null)
const loading = ref(true)
const notFound = ref(false)
const failed = ref(false)

async function load() {
  loading.value = true
  notFound.value = false
  failed.value = false
  try {
    event.value = await eventsApi.get(props.eventId)
  }
  catch (caught) {
    const status = toApiError(caught).status
    if (status === 404 || status === 403) notFound.value = true
    else failed.value = true
  }
  finally {
    loading.value = false
  }
}

function onSaved(saved: EventItem) {
  void router.push(`/spaces/${saved.spaceId}/events/${saved.id}`)
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="editor">
    <NuxtLink :to="`/spaces/${spaceId}/events/${eventId}`" class="tap-link">{{ t('events.detail.back') }}</NuxtLink>
    <h2>{{ t('events.form.editTitle') }}</h2>
    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="event-not-found">
      <EmptyState :title="t('events.detail.notFoundTitle')" :hint="t('events.detail.notFoundHint')">
        <NuxtLink :to="`/spaces/${spaceId}/events`">{{ t('events.detail.back') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <BaseCard v-else-if="failed || !event"><ErrorState @retry="load" /></BaseCard>
    <BaseCard v-else-if="!event.canManage"><EmptyState :title="t('events.form.forbidden')" /></BaseCard>
    <EventForm v-else :space-id="spaceId" :event="event" @saved="onSaved" />
  </div>
</template>

<style scoped>
.editor { display: grid; gap: var(--space-3); }
.editor h2 { margin: 0; }
</style>
