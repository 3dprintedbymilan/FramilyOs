<script setup lang="ts">
import type { CoupleOverview, DateNightIdea } from '~/utils/couple'
import { coupleTitle, countdown, milestoneLabel, nextMilestone, normalizeOverview } from '~/utils/couple'
import type { Milestone } from '~/utils/couple'
import { formatDateKey } from '~/utils/calendar'

const props = defineProps<{ spaceId: string, archived: boolean }>()

const { t, locale, me } = useAuthorText()
const coupleApi = useCoupleApi(props.spaceId)

const overview = ref<CoupleOverview | null>(null)
const loading = ref(true)
const failed = ref(false)

async function load() {
  loading.value = true
  failed.value = false
  try {
    overview.value = normalizeOverview(await coupleApi.overview())
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}
onMounted(() => void load())

const title = computed(() => (overview.value ? coupleTitle(overview.value.info, me.value.displayName) : ''))
const next = computed(() => (overview.value ? nextMilestone(overview.value.info) : null))
const anniversary = computed(() => overview.value?.info.nextAnniversary ?? null)

function milestoneText(milestone: Pick<Milestone, 'key' | 'label' | 'daysFromStart'>): string {
  const label = milestoneLabel(milestone)
  return label.key ? t(label.key, label.count) : label.text
}

function countdownText(daysUntil: number | null): string {
  const value = countdown(daysUntil)
  if (!value) return ''
  if (value.kind === 'today') return t('couple.countdown.today')
  if (value.kind === 'tomorrow') return t('couple.countdown.tomorrow')
  if (value.kind === 'days') return t('couple.countdown.days', value.count)
  return t('couple.countdown.past', value.count)
}

const day = (key: string) => formatDateKey(key.slice(0, 10), locale.value)

const random = ref<DateNightIdea | null>(null)
const randomEmpty = ref(false)
const randomFailed = ref(false)
const picking = ref(false)

async function pickRandom() {
  picking.value = true
  randomFailed.value = false
  randomEmpty.value = false
  try {
    random.value = await coupleApi.randomIdea()
    randomEmpty.value = !random.value
  }
  catch {
    randomFailed.value = true
  }
  finally {
    picking.value = false
  }
}
</script>

<template>
  <LoadingState v-if="loading" />
  <BaseCard v-else-if="failed || !overview"><ErrorState :message="t('couple.loadFailed')" @retry="load" /></BaseCard>
  <div v-else class="overview">
    <BaseCard class="hero" data-testid="couple-hero">
      <p class="hero__names" data-testid="couple-title">{{ title }}</p>
      <template v-if="overview.info.daysTogether !== null">
        <p class="hero__count" data-testid="days-together">{{ t('couple.daysTogether', overview.info.daysTogether) }}</p>
        <p class="cmuted">{{ t('couple.since', { date: day(overview.info.startDate ?? '') }) }}</p>
      </template>
      <template v-else>
        <p class="hero__count hero__count--empty">{{ t('couple.noStartDate') }}</p>
        <NuxtLink v-if="!archived" :to="`/spaces/${spaceId}/couple/settings`" class="cbtn-link" data-testid="set-start-date">{{ t('couple.setStartDate') }}</NuxtLink>
      </template>
    </BaseCard>

    <BaseCard v-if="next || anniversary" data-testid="next-milestone">
      <h3>{{ t('couple.next.title') }}</h3>
      <p v-if="next" class="next">
        <strong>{{ milestoneText(next) }}</strong>
        <span data-testid="next-milestone-countdown">{{ countdownText(next.daysUntil) }}</span>
        <span class="cmuted">{{ day(next.date) }}</span>
      </p>
      <p v-if="anniversary" class="next" data-testid="next-anniversary">
        <strong>{{ t('couple.milestone.years', anniversary.years) }}</strong>
        <span>{{ countdownText(anniversary.daysUntil) }}</span>
        <span class="cmuted">{{ day(anniversary.date) }}</span>
      </p>
    </BaseCard>

    <BaseCard data-testid="upcoming-strip">
      <h3>{{ t('couple.upcoming.title') }}</h3>
      <p v-if="!overview.upcoming.length" class="cmuted" data-testid="upcoming-empty">{{ t('couple.upcoming.empty') }}</p>
      <ul v-else class="clist">
        <li v-for="item in overview.upcoming" :key="`${item.type}:${item.id}:${item.start}`" class="row" data-testid="upcoming-item">
          <span class="row__title">{{ item.title }}</span>
          <span class="cmuted">{{ day(item.start) }}</span>
        </li>
      </ul>
    </BaseCard>

    <BaseCard data-testid="recent-timeline">
      <h3>{{ t('couple.timeline.latest') }}</h3>
      <p v-if="!overview.recentTimeline.length" class="cmuted" data-testid="recent-empty">{{ t('couple.timeline.emptyShort') }}</p>
      <ul v-else class="clist">
        <li v-for="entry in overview.recentTimeline" :key="entry.id" class="row" data-testid="recent-entry">
          <span class="row__title">{{ entry.title }}</span>
          <span class="cmuted">{{ day(entry.date) }}</span>
        </li>
      </ul>
      <NuxtLink :to="`/spaces/${spaceId}/couple/timeline`" class="tap-link">{{ t('couple.timeline.openAll') }}</NuxtLink>
    </BaseCard>

    <BaseCard data-testid="date-night-card">
      <h3>{{ t('couple.dateNights.cardTitle') }}</h3>
      <p v-if="overview.plannedDateNight" class="next" data-testid="planned-date-night">
        <strong>{{ overview.plannedDateNight.title }}</strong>
        <span v-if="overview.plannedDateNight.plannedFor" class="cmuted">{{ day(overview.plannedDateNight.plannedFor) }}</span>
      </p>
      <p v-else class="cmuted">{{ t('couple.dateNights.nonePlanned') }}</p>
      <p v-if="overview.lastDateNightAt" class="cmuted">{{ t('couple.dateNights.last', { date: day(overview.lastDateNightAt) }) }}</p>
      <p class="cmuted" data-testid="idea-count">{{ t('couple.dateNights.ideaCount', overview.dateNightIdeasCount) }}</p>
      <div class="cactions">
        <NuxtLink v-if="!archived" :to="`/spaces/${spaceId}/couple/date-nights`" class="cbtn-link" data-testid="plan-date-night">{{ t('couple.dateNights.plan') }}</NuxtLink>
        <BaseButton v-if="overview.dateNightIdeasCount > 0" variant="secondary" :loading="picking" data-testid="random-idea" @click="pickRandom">{{ t('couple.dateNights.random') }}</BaseButton>
      </div>
      <p v-if="random" class="random" role="status" data-testid="random-result">{{ t('couple.dateNights.randomResult', { title: random.title }) }}</p>
      <p v-else-if="randomEmpty" class="cmuted" role="status">{{ t('couple.dateNights.randomNone') }}</p>
      <p v-if="randomFailed" class="random-error" role="alert">{{ t('couple.errors.generic') }}</p>
    </BaseCard>

    <BaseCard data-testid="shared-notes-card">
      <h3>{{ t('couple.notes.sharedTitle') }}</h3>
      <p data-testid="shared-notes-count">{{ t('couple.notes.sharedCount', overview.sharedNotesCount) }}</p>
      <NuxtLink :to="`/spaces/${spaceId}/couple/notes`" class="tap-link">{{ t('couple.notes.open') }}</NuxtLink>
    </BaseCard>
  </div>
</template>

<style scoped>
.overview { display: grid; gap: var(--space-4); }
h3 { margin: 0 0 var(--space-2); font-size: 1.05rem; }
.hero { display: grid; gap: var(--space-2); text-align: center; justify-items: center; }
.hero__names { margin: 0; font-size: 1.15rem; font-weight: 700; overflow-wrap: anywhere; }
.hero__count { margin: 0; font-size: 2rem; font-weight: 800; color: var(--accent); }
.hero__count--empty { font-size: 1.1rem; color: var(--text-muted); font-weight: 600; }
.next { display: flex; flex-wrap: wrap; gap: var(--space-2) var(--space-3); align-items: baseline; margin: 0 0 var(--space-2); }
.row { display: flex; flex-wrap: wrap; justify-content: space-between; gap: var(--space-2); min-width: 0; }
.row__title { overflow-wrap: anywhere; font-weight: 600; }
.random { margin: var(--space-3) 0 0; font-weight: 600; overflow-wrap: anywhere; }
.random-error { margin: var(--space-2) 0 0; color: var(--danger); }
@media (min-width: 900px) {
  .overview { grid-template-columns: repeat(2, minmax(0, 1fr)); align-items: start; }
  .hero, [data-testid='recent-timeline'] { grid-column: 1 / -1; }
}
</style>
