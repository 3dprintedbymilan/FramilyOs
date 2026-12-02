<script setup lang="ts">
import type { BusyInterval } from '~/utils/calendarSync'

const props = defineProps<{ startsAt: string | null, endsAt: string | null }>()

const { t } = useI18n()
const busyApi = useCalendarBusyApi()

const intervals = ref<BusyInterval[]>([])
let timer: ReturnType<typeof setTimeout> | undefined
let ticket = 0

const startMs = computed(() => (props.startsAt ? Date.parse(props.startsAt) : Number.NaN))
const endMs = computed(() => (props.endsAt ? Date.parse(props.endsAt) : null))
const busy = computed(() => overlappingBusy(intervals.value, startMs.value, endMs.value).length > 0)

async function refresh() {
  const current = ++ticket
  const from = startMs.value
  if (Number.isNaN(from)) {
    intervals.value = []
    return
  }
  const to = endMs.value !== null && endMs.value > from ? endMs.value : from + 3_600_000
  try {
    const result = await busyApi.range(new Date(from).toISOString(), new Date(to).toISOString())
    if (current === ticket) intervals.value = result
  }
  catch {
    if (current === ticket) intervals.value = []
  }
}

function schedule() {
  clearTimeout(timer)
  timer = setTimeout(() => void refresh(), 400)
}

watch(() => [props.startsAt, props.endsAt], schedule)
onMounted(() => void refresh())
onBeforeUnmount(() => {
  clearTimeout(timer)
  ticket += 1
})
</script>

<template>
  <p v-if="busy" class="busy-hint" role="status" data-testid="busy-hint">{{ t('calendar.sync.busyHintBanner') }}</p>
</template>

<style scoped>
.busy-hint { margin: 0; padding: var(--space-3) var(--space-4); border-radius: var(--radius-md); border: 1px solid var(--warning, currentcolor); background: var(--surface-2); font-weight: 600; }
</style>
