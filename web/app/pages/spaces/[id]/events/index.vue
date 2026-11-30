<script setup lang="ts">
const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const id = String(route.params.id)
useHead({ title: t('nav.events') })

const views = ['list', 'month'] as const
type View = (typeof views)[number]
const view = computed<View>(() => (route.query.view === 'month' ? 'month' : 'list'))

function setView(next: View) {
  void router.replace({ query: next === 'list' ? {} : { view: next } })
}
</script>

<template>
  <EventsShell>
    <div class="head">
      <h2>{{ t('nav.events') }}</h2>
      <NuxtLink :to="`/spaces/${id}/events/new`" class="new" data-testid="new-event">{{ t('events.newEvent') }}</NuxtLink>
    </div>
    <div class="views" role="group" :aria-label="t('events.viewLabel')">
      <button
        v-for="option in views"
        :key="option"
        type="button"
        class="views__btn"
        :aria-pressed="view === option"
        :data-testid="`view-${option}`"
        @click="setView(option)"
      >
        {{ t(`events.views.${option}`) }}
      </button>
    </div>
    <EventList v-if="view === 'list'" :space-id="id" />
    <EventMonth v-else :space-id="id" />
  </EventsShell>
</template>

<style scoped>
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-3); }
.head h2 { margin: 0; }
.new {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  background: var(--accent);
  color: var(--accent-contrast);
  font-weight: 600;
  text-decoration: none;
}
.views { display: inline-flex; justify-self: start; border: 1px solid var(--border); border-radius: var(--radius-md); overflow: hidden; }
.views__btn {
  min-height: 44px;
  min-width: 88px;
  padding: 0 var(--space-4);
  border: 0;
  background: var(--surface);
  color: var(--text-muted);
  font: inherit;
  cursor: pointer;
}
.views__btn[aria-pressed='true'] { background: var(--accent); color: var(--accent-contrast); font-weight: 700; }
</style>
