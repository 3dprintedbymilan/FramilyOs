<script setup lang="ts">
import type { EventFormField, EventFormState, EventItem } from '~/utils/events'

const props = defineProps<{ spaceId: string, event?: EventItem }>()
const emit = defineEmits<{ saved: [event: EventItem] }>()

const { t } = useI18n()
const eventsApi = useEventsApi(props.spaceId)
const feedApi = useFeedApi(props.spaceId)

const editing = computed(() => !!props.event)
const browserZone = localTimeZone()
const form = reactive<EventFormState>(props.event ? eventToForm(props.event) : defaultEventForm(new Date(), browserZone))
const initial = JSON.stringify(form)

const zones = computed(() => timeZoneOptions([form.timeZone, browserZone, props.event?.timeZone ?? '']))

interface Cover {
  file: File | null
  contentType: string
  previewUrl: string | null
  key: string | null
  removed: boolean
  progress: number
  uploading: boolean
}
const cover = reactive<Cover>({ file: null, contentType: '', previewUrl: null, key: null, removed: false, progress: 0, uploading: false })
const coverNotice = ref('')
const picker = ref<HTMLInputElement | null>(null)

const shownCover = computed(() => cover.previewUrl ?? (cover.removed ? null : props.event?.coverImageUrl ?? null))
const coverChanged = computed(() => !!cover.file || cover.removed)
const dirty = computed(() => JSON.stringify(form) !== initial || coverChanged.value)

const errors = reactive<Partial<Record<EventFormField | 'coverImageKey', string>>>({})
const failure = ref('')
const busy = ref(false)
let saved = false

const startDate = computed({
  get: () => form.start.slice(0, 10),
  set: (value: string) => { form.start = `${value}T${form.start.slice(11, 16) || '09:00'}` },
})
const endDate = computed({
  get: () => form.end.slice(0, 10),
  set: (value: string) => { form.end = value ? `${value}T${form.end.slice(11, 16) || '00:00'}` : '' },
})

const busyRange = computed(() => {
  const zone = form.timeZone
  const startMs = zonedWallToUtcMs(form.allDay ? `${form.start.slice(0, 10)}T00:00` : form.start, zone)
  if (startMs === null) return { startsAt: null, endsAt: null }
  const endWall = form.allDay ? (form.end ? `${addDays(form.end.slice(0, 10), 1)}T00:00` : '') : form.end
  const endMs = endWall ? zonedWallToUtcMs(endWall, zone) : null
  return {
    startsAt: new Date(startMs).toISOString(),
    endsAt: endMs !== null && endMs > startMs ? new Date(endMs).toISOString() : null,
  }
})

// Moving the start keeps the length of the event, so the default end time never ends up before a later start.
watch(() => form.start, (next, previous) => {
  if (!form.end || !next || !previous) return
  const wall = (value: string) => Date.parse(`${value.slice(0, 16)}:00Z`)
  const length = wall(form.end) - wall(previous)
  if (Number.isNaN(length) || Number.isNaN(wall(next)) || length < 0) return
  form.end = new Date(wall(next) + length).toISOString().slice(0, 16)
})

function onPick(event: Event) {
  const input = event.target as HTMLInputElement
  const files = Array.from(input.files ?? []).slice(0, 1)
  input.value = ''
  coverNotice.value = ''
  const { accepted, issues } = validateImages(0, files)
  const issue = issues[0]
  if (issue) {
    coverNotice.value = issue.reason === 'size'
      ? t('feed.validation.tooLarge', { name: issue.name })
      : t('feed.validation.wrongType', { name: issue.name })
    return
  }
  const pick = accepted[0]
  if (!pick) return
  if (cover.previewUrl) URL.revokeObjectURL(cover.previewUrl)
  cover.file = pick.file
  cover.contentType = pick.contentType
  cover.previewUrl = URL.createObjectURL(pick.file)
  cover.key = null
  cover.removed = false
  delete errors.coverImageKey
}

function removeCover() {
  if (cover.previewUrl) URL.revokeObjectURL(cover.previewUrl)
  cover.file = null
  cover.previewUrl = null
  cover.key = null
  cover.removed = !!props.event?.coverImageKey
  coverNotice.value = ''
}

function clearErrors() {
  for (const key of Object.keys(errors)) delete errors[key as keyof typeof errors]
}

const fieldIds: Record<EventFormField, string> = {
  title: 'event-title',
  description: 'event-description',
  start: 'event-start',
  end: 'event-end',
  timeZone: 'event-timezone',
  location: 'event-location',
  capacity: 'event-capacity',
}

function focusFirstError() {
  void nextTick(() => {
    const first = (Object.keys(fieldIds) as EventFormField[]).find((field) => errors[field])
    if (!first) return
    const host = document.getElementById(fieldIds[first])
    const target = host?.matches('input,select,textarea') ? host : host?.querySelector('input,select,textarea')
    ;(target as HTMLElement | null | undefined)?.focus()
  })
}

async function submit() {
  if (busy.value) return
  clearErrors()
  failure.value = ''
  const issues = validateEventForm(form)
  for (const [field, issue] of Object.entries(issues)) errors[field as EventFormField] = t(`events.form.validation.${issue}`)
  if (Object.keys(issues).length) {
    focusFirstError()
    return
  }
  busy.value = true
  try {
    if (cover.file && !cover.key) {
      cover.uploading = true
      cover.progress = 0
      try {
        cover.key = await feedApi.uploadImage(cover.file, cover.contentType, (fraction) => { cover.progress = fraction })
      }
      catch {
        failure.value = t('events.form.uploadFailed')
        return
      }
      finally {
        cover.uploading = false
      }
    }
    const coverKey = cover.file ? cover.key : cover.removed ? null : props.event?.coverImageKey ?? null
    const body = buildEventBody(form, coverKey, props.event ? { rsvpClosed: props.event.rsvpClosed } : {})
    try {
      const result = props.event ? await eventsApi.update(props.event.id, body) : await eventsApi.create(body)
      saved = true
      emit('saved', result)
    }
    catch (caught) {
      const api = toApiError(caught)
      Object.assign(errors, mapServerFields(api.fields))
      if (api.status === 403) failure.value = t('events.form.forbidden')
      else if (api.status === 404) failure.value = t('events.form.gone')
      else if (!Object.keys(api.fields).length) failure.value = t('events.form.failed')
      focusFirstError()
    }
  }
  finally {
    busy.value = false
  }
}

onBeforeRouteLeave(() => {
  if (dirty.value && !saved && !window.confirm(t('events.form.unsaved'))) return false
})

function onBeforeUnload(event: BeforeUnloadEvent) {
  if (dirty.value && !saved) event.preventDefault()
}

onMounted(() => window.addEventListener('beforeunload', onBeforeUnload))
onBeforeUnmount(() => {
  window.removeEventListener('beforeunload', onBeforeUnload)
  if (cover.previewUrl) URL.revokeObjectURL(cover.previewUrl)
})
</script>

<template>
  <BaseCard>
    <form class="form" novalidate data-testid="event-form" @submit.prevent="submit">
      <BaseInput id="event-title" v-model="form.title" :label="t('events.form.title')" :error="errors.title" />

      <div class="field">
        <label for="event-description" class="field__label">{{ t('events.form.description') }}</label>
        <textarea
          id="event-description"
          v-model="form.description"
          class="field__input field__input--area"
          rows="4"
          :aria-invalid="!!errors.description"
          :aria-describedby="errors.description ? 'event-description-error' : undefined"
        />
        <p v-if="errors.description" id="event-description-error" class="field__error" role="alert">{{ errors.description }}</p>
      </div>

      <label class="switch">
        <input v-model="form.allDay" type="checkbox" class="switch__input" role="switch" data-testid="all-day">
        <span>{{ t('events.form.allDay') }}</span>
      </label>

      <div class="pair">
        <template v-if="form.allDay">
          <BaseInput id="event-start" v-model="startDate" type="date" :label="t('events.form.startDate')" :error="errors.start" />
          <BaseInput id="event-end" v-model="endDate" type="date" :label="t('events.form.endDate')" :error="errors.end" />
        </template>
        <template v-else>
          <BaseInput id="event-start" v-model="form.start" type="datetime-local" :label="t('events.form.start')" :error="errors.start" />
          <BaseInput id="event-end" v-model="form.end" type="datetime-local" :label="t('events.form.end')" :error="errors.end" />
        </template>
      </div>

      <CalendarBusyHint :starts-at="busyRange.startsAt" :ends-at="busyRange.endsAt" />

      <div class="field">
        <label for="event-timezone" class="field__label">{{ t('events.form.timeZone') }}</label>
        <select
          id="event-timezone"
          v-model="form.timeZone"
          class="field__input"
          aria-describedby="event-timezone-hint"
          :aria-invalid="!!errors.timeZone"
        >
          <option v-for="zone in zones" :key="zone" :value="zone">{{ zone }}</option>
        </select>
        <p id="event-timezone-hint" class="field__hint">{{ t('events.form.timeZoneHint') }}</p>
        <p v-if="errors.timeZone" class="field__error" role="alert">{{ errors.timeZone }}</p>
      </div>

      <BaseInput id="event-location" v-model="form.location" :label="t('events.form.location')" :error="errors.location" />

      <div class="field">
        <BaseInput id="event-capacity" v-model="form.capacity" type="number" :label="t('events.form.capacity')" :error="errors.capacity" />
        <p class="field__hint">{{ t('events.form.capacityHint') }}</p>
      </div>

      <fieldset class="cover">
        <legend class="field__label">{{ t('events.form.cover') }}</legend>
        <img v-if="shownCover" :src="shownCover" alt="" class="cover__preview" data-testid="cover-preview">
        <input
          ref="picker"
          type="file"
          class="visually-hidden"
          accept="image/jpeg,image/png,image/webp,image/heic,image/heif,.heic,.heif"
          data-testid="cover-input"
          tabindex="-1"
          aria-hidden="true"
          @change="onPick"
        >
        <div class="cover__bar">
          <BaseButton variant="secondary" :disabled="busy" @click="picker?.click()">
            {{ shownCover ? t('events.form.changeCover') : t('events.form.addCover') }}
          </BaseButton>
          <BaseButton v-if="shownCover" variant="ghost" :disabled="busy" @click="removeCover">{{ t('events.form.removeCover') }}</BaseButton>
        </div>
        <p v-if="cover.uploading" class="field__hint" role="status">{{ t('events.form.uploading', { percent: Math.round(cover.progress * 100) }) }}</p>
        <p v-if="coverNotice" class="field__error" role="alert" data-testid="cover-notice">{{ coverNotice }}</p>
        <p v-if="errors.coverImageKey" class="field__error" role="alert">{{ errors.coverImageKey }}</p>
      </fieldset>

      <p v-if="failure" class="field__error" role="alert" data-testid="form-failure">{{ failure }}</p>

      <div class="actions">
        <BaseButton type="submit" :loading="busy" data-testid="save-event">
          {{ busy ? (editing ? t('events.form.saving') : t('events.form.creating')) : (editing ? t('events.form.save') : t('events.form.create')) }}
        </BaseButton>
        <NuxtLink :to="editing ? `/spaces/${spaceId}/events/${event!.id}` : `/spaces/${spaceId}/events`" class="cancel">{{ t('common.cancel') }}</NuxtLink>
      </div>
    </form>
  </BaseCard>
</template>

<style scoped>
.form { display: grid; gap: var(--space-4); max-width: 640px; }
.field { display: grid; gap: var(--space-1); }
.field__label { font-weight: 600; font-size: 0.9rem; padding: 0; }
.field__input {
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  width: 100%;
}
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__hint { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.switch { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; font-weight: 600; cursor: pointer; }
.switch__input { width: 24px; height: 24px; accent-color: var(--accent); flex: none; }
.pair { display: grid; gap: var(--space-4); }
@media (min-width: 640px) {
  .pair { grid-template-columns: 1fr 1fr; }
}
.cover { display: grid; gap: var(--space-3); border: 0; margin: 0; padding: 0; min-width: 0; }
.cover__preview { display: block; width: 100%; height: auto; max-height: 60vh; object-fit: contain; border-radius: var(--radius-md); background: var(--surface-2); }
.cover__bar { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.cancel { display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--space-3); }
</style>
