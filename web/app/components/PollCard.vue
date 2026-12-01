<script setup lang="ts">
import type { Poll } from '~/utils/polls'

const props = defineProps<{ poll: Poll }>()

const locale = useDateLocale()
const rows = computed(() => resultRows(props.poll))
const tied = computed(() => rows.value.filter((row) => row.winner).length > 1)
</script>

<template>
  <article class="card" data-testid="poll-card" :data-poll-id="poll.id">
    <h3 class="card__title">
      <NuxtLink :to="`/spaces/${poll.spaceId}/polls/${poll.id}`" class="card__link" data-testid="poll-link">{{ poll.question }}</NuxtLink>
    </h3>
    <PollMeta :poll="poll" />
    <ul class="card__options">
      <li v-for="row in rows" :key="row.option.id">
        <PollResultRow :row="row" :label="optionLabel(row.option, locale)" :tied="tied" :row-id="`card-${poll.id}-${row.option.id}`" />
      </li>
    </ul>
  </article>
</template>

<style scoped>
.card { display: grid; gap: var(--space-3); padding: var(--space-4); background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius-lg); box-shadow: var(--shadow); min-width: 0; }
.card__title { margin: 0; font-size: 1.1rem; overflow-wrap: anywhere; }
.card__link { display: inline-flex; align-items: center; min-height: 44px; color: var(--text); text-decoration: none; }
@media (hover: hover) {
  .card__link:hover { text-decoration: underline; }
}
.card__options { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
</style>
