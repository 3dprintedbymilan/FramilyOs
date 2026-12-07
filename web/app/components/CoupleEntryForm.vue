<script setup lang="ts">
import type { EntryFormState, TimelineEntry } from '~/utils/couple'
import { buildEntryBody, coupleErrorKey, defaultEntryForm, entryToForm, issueKey, maxEntryBody, maxEntryPhotos, maxEntryTitle, timelineKinds, toggleMedia, validateEntryForm } from '~/utils/couple'
import type { Media } from '~/utils/memories'
import { dayKeyOf } from '~/utils/events'

const props = defineProps<{ spaceId: string, entry: TimelineEntry | null, media: Media[], mediaFailed: boolean }>()
const emit = defineEmits<{ saved: [entry: TimelineEntry], cancel: [] }>()

const { t } = useI18n()
const coupleApi = useCoupleApi(props.spaceId)

const form = reactive<EntryFormState>(props.entry ? entryToForm(props.entry) : defaultEntryForm(dayKeyOf(Date.now(), Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC')))
const issues = ref<ReturnType<typeof validateEntryForm>>({})
const serverErrors = ref<Record<string, string>>({})
const failure = ref('')
const busy = ref(false)

const message = (field: keyof EntryFormState) => (issues.value[field] ? t(issueKey(issues.value[field]), { max: field === 'title' ? maxEntryTitle : maxEntryBody }) : serverErrors.value[field] ?? '')
const described = (field: keyof EntryFormState) => (message(field) ? `entry-${field}-error` : undefined)

function toggle(id: string) {
  form.mediaItemIds = toggleMedia(form.mediaItemIds, id)
}

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  issues.value = validateEntryForm(form)
  const first = Object.keys(issues.value)[0]
  if (first) {
    void nextTick(() => document.getElementById(`entry-${first}`)?.focus())
    return
  }
  busy.value = true
  try {
    const body = buildEntryBody(form)
    emit('saved', props.entry ? await coupleApi.updateEntry(props.entry.id, body) : await coupleApi.createEntry(body))
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = error.fields
    if (!Object.keys(error.fields).length) failure.value = t(coupleErrorKey(error, 'couple.timeline.saveFailed'))
  }
  finally {
    busy.value = false
  }
}

onMounted(() => document.getElementById('entry-title')?.focus())
</script>

<template>
  <BaseCard>
    <form class="cform" novalidate data-testid="entry-form" @submit.prevent="submit" @keydown.esc="emit('cancel')">
      <h3>{{ entry ? t('couple.timeline.edit') : t('couple.timeline.add') }}</h3>
      <CoupleField id="entry-title" :label="t('couple.timeline.fields.title')" :error="message('title')">
        <input id="entry-title" v-model="form.title" class="cfield__input" type="text" :maxlength="maxEntryTitle" autocomplete="off" :aria-invalid="!!message('title')" :aria-describedby="described('title')" data-testid="entry-title">
      </CoupleField>
      <CoupleField id="entry-date" :label="t('couple.timeline.fields.date')" :error="message('date')">
        <input id="entry-date" v-model="form.date" class="cfield__input" type="date" :aria-invalid="!!message('date')" :aria-describedby="described('date')" data-testid="entry-date">
      </CoupleField>
      <CoupleField id="entry-kind" :label="t('couple.timeline.fields.kind')">
        <select id="entry-kind" v-model="form.kind" class="cfield__input" data-testid="entry-kind">
          <option v-for="kind in timelineKinds" :key="kind" :value="kind">{{ t(`couple.timeline.kinds.${kind}`) }}</option>
        </select>
      </CoupleField>
      <CoupleField id="entry-body" :label="t('couple.timeline.fields.body')" :error="message('body')">
        <textarea id="entry-body" v-model="form.body" class="cfield__input cfield__input--area" rows="4" :maxlength="maxEntryBody" :aria-invalid="!!message('body')" :aria-describedby="described('body')" data-testid="entry-body" />
      </CoupleField>

      <fieldset class="photos">
        <legend class="cfield__label">{{ t('couple.timeline.photos.legend', { count: form.mediaItemIds.length, max: maxEntryPhotos }) }}</legend>
        <p v-if="mediaFailed" class="cmuted" data-testid="photos-unavailable">{{ t('couple.timeline.photos.unavailable') }}</p>
        <p v-else-if="!media.length" class="cmuted" data-testid="photos-empty">{{ t('couple.timeline.photos.empty') }}</p>
        <ul v-else class="grid">
          <li v-for="item in media" :key="item.id">
            <button
              type="button"
              class="pick"
              :aria-pressed="form.mediaItemIds.includes(item.id)"
              :aria-label="item.caption || t('couple.timeline.photos.item', { date: item.takenAt.slice(0, 10) })"
              :disabled="!form.mediaItemIds.includes(item.id) && form.mediaItemIds.length >= maxEntryPhotos"
              data-testid="photo-pick"
              @click="toggle(item.id)"
            >
              <img :src="item.thumbnailUrl ?? item.url" alt="" loading="lazy">
            </button>
          </li>
        </ul>
      </fieldset>

      <p v-if="failure" class="cfield__error" role="alert" data-testid="entry-error">{{ failure }}</p>
      <div class="cactions">
        <BaseButton type="submit" :loading="busy" data-testid="entry-submit">{{ t('common.save') }}</BaseButton>
        <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
      </div>
    </form>
  </BaseCard>
</template>

<style scoped>
h3 { margin: 0; }
.photos { border: 0; padding: 0; margin: 0; min-width: 0; display: grid; gap: var(--space-2); }
.grid { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-2); grid-template-columns: repeat(auto-fill, minmax(72px, 1fr)); }
.pick { position: relative; display: block; width: 100%; aspect-ratio: 1; padding: 0; border: 3px solid transparent; border-radius: var(--radius-md); overflow: hidden; background: var(--surface-2); cursor: pointer; }
.pick[aria-pressed='true'] { border-color: var(--accent); }
.pick[aria-pressed='true']::after { content: '✓'; position: absolute; top: 4px; right: 4px; width: 22px; height: 22px; display: grid; place-items: center; border-radius: 50%; background: var(--accent); color: var(--accent-contrast); font-size: 0.9rem; font-weight: 700; }
.pick:disabled { opacity: 0.4; cursor: not-allowed; }
.pick img { width: 100%; height: 100%; object-fit: cover; display: block; }
</style>
