<script setup lang="ts">
import type { Festival, FestivalFormErrors } from '~/utils/festivals'
import { festivalErrorKey, mapFestivalServerFields, maxFestivals, normalizeFestivals } from '~/utils/festivals'
import { formatDateRange, hasTripErrors } from '~/utils/trips'

const props = defineProps<{ spaceId: string }>()

const router = useRouter()
const { t } = useI18n()
const locale = useDateLocale()
const api = useFestivalsApi(props.spaceId)

const festivals = ref<Festival[]>([])
const loading = ref(true)
const failed = ref(false)
const adding = ref(false)
const error = ref('')

const full = computed(() => festivals.value.length >= maxFestivals)

async function load() {
  loading.value = true
  failed.value = false
  try {
    festivals.value = normalizeFestivals(await api.list()).sort((a, b) => a.startDate.localeCompare(b.startDate) || a.name.localeCompare(b.name))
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

async function save(body: Record<string, unknown>): Promise<FestivalFormErrors | null> {
  error.value = ''
  try {
    const created = await api.create(body)
    await router.push(`/spaces/${props.spaceId}/festivals/${created.id}`)
    return null
  }
  catch (caught) {
    const apiError = toApiError(caught)
    const mapped = mapFestivalServerFields(apiError.fields)
    if (hasTripErrors(mapped)) return mapped
    error.value = t(festivalErrorKey(apiError, 'festivals.errors.saveFailed'))
    return {}
  }
}
</script>

<template>
  <div class="tp-stack">
    <div class="tp-row tp-row--between">
      <h2 class="title">{{ t('nav.trips') }}</h2>
      <BaseButton v-if="!adding" :disabled="full" data-testid="add-festival" @click="adding = true">{{ t('festivals.addNew') }}</BaseButton>
    </div>
    <TripsNav :space-id="spaceId" current="festivals" />
    <p v-if="full" class="tp-hint">{{ t('festivals.full', { max: maxFestivals }) }}</p>

    <BaseCard v-if="adding">
      <FestivalForm id-prefix="add-festival" :save="save" @cancel="adding = false" />
      <p v-if="error" class="tp-error" role="alert" data-testid="festival-error">{{ error }}</p>
    </BaseCard>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('festivals.loadFailed')" @retry="load" /></BaseCard>
    <BaseCard v-else-if="!festivals.length" data-testid="festivals-empty">
      <EmptyState :title="t('festivals.empty.title')" :hint="t('festivals.empty.hint')" />
    </BaseCard>
    <ul v-else class="tp-list" data-testid="festival-list">
      <li v-for="festival in festivals" :key="festival.id" class="card" data-testid="festival-card">
        <h3 class="card__title">
          <NuxtLink :to="`/spaces/${spaceId}/festivals/${festival.id}`" class="card__link tp-wrap" data-testid="festival-link">{{ festival.name }}</NuxtLink>
        </h3>
        <p v-if="festival.location" class="card__line tp-wrap">{{ festival.location }}</p>
        <p class="card__line" data-testid="festival-dates">{{ formatDateRange(festival.startDate, festival.endDate, locale) }}</p>
        <p class="card__line" data-testid="festival-counts">{{ t('festivals.counts', { acts: festival.acts, mine: festival.myActs }) }}</p>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.title { margin: 0; }
.card { display: grid; gap: var(--space-1); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-lg); box-shadow: var(--shadow); min-width: 0; }
.card__title { margin: 0; font-size: 1.1rem; }
.card__link { display: inline-flex; align-items: center; min-height: 44px; color: var(--text); text-decoration: none; }
.card__line { margin: 0; color: var(--text-muted); }
@media (hover: hover) {
  .card__link:hover { text-decoration: underline; }
}
</style>
