<script setup lang="ts">
import type { NotificationPreferences, PrefCategory, PrefChannel } from '~/utils/notificationPrefs'
import {
  clonePreferences,
  isLocked,
  prefCategories,
  prefChannels,
  samePreferences,
  toggleMuted,
  validateQuietHours,
} from '~/utils/notificationPrefs'
import { timeZoneOptions } from '~/utils/events'
import type { SpaceSummary } from '~/utils/spaces'

const { t } = useI18n()
const prefsApi = useNotificationPrefsApi()
const api = useApi()

const saved = ref<NotificationPreferences | null>(null)
const draft = ref<NotificationPreferences | null>(null)
const loading = ref(true)
const failed = ref(false)
const saving = ref(false)
const notice = ref('')
const saveError = ref('')
const spaces = ref<SpaceSummary[]>([])
const spacesFailed = ref(false)
const showErrors = ref(false)

const channels = computed(() => prefChannels.filter((channel) => channel !== 'push' || draft.value?.pushAvailable))
const quietErrors = computed(() => (draft.value ? validateQuietHours(draft.value.quietHours) : {}))
const hasErrors = computed(() => Object.keys(quietErrors.value).length > 0)
const dirty = computed(() => !!draft.value && !!saved.value && !samePreferences(draft.value, saved.value))
const zones = computed(() => timeZoneOptions([draft.value?.quietHours.timeZone ?? '']))

const timeErrorText = (kind: 'invalid' | 'same' | undefined) => kind ? t(`notificationSettings.quiet.errors.${kind}`) : ''

function setFlag(category: PrefCategory, channel: PrefChannel, value: boolean) {
  if (!draft.value || isLocked(category, channel)) return
  draft.value.categories[category][channel] = value
  notice.value = ''
}

function isMuted(spaceId: string) {
  return draft.value?.mutedSpaceIds.includes(spaceId) ?? false
}

function setMuted(spaceId: string, muted: boolean) {
  if (!draft.value) return
  draft.value.mutedSpaceIds = toggleMuted(draft.value.mutedSpaceIds, spaceId, muted)
  notice.value = ''
}

async function loadSpaces() {
  spacesFailed.value = false
  try {
    const response = await api.get<SpaceSummary[] | { items: SpaceSummary[] }>('/api/spaces')
    spaces.value = Array.isArray(response) ? response : response?.items ?? []
  }
  catch {
    spacesFailed.value = true
  }
}

async function load() {
  loading.value = true
  failed.value = false
  try {
    const [prefs] = await Promise.all([prefsApi.get(), loadSpaces()])
    saved.value = prefs
    draft.value = clonePreferences(prefs)
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function save() {
  if (!draft.value || saving.value) return
  showErrors.value = true
  if (hasErrors.value) return
  saving.value = true
  notice.value = ''
  saveError.value = ''
  try {
    const result = await prefsApi.save(draft.value)
    saved.value = result
    draft.value = clonePreferences(result)
    showErrors.value = false
    notice.value = t('notificationSettings.saved')
  }
  catch (caught) {
    saveError.value = toApiError(caught).status === 400 ? t('notificationSettings.saveInvalid') : t('notificationSettings.saveFailed')
  }
  finally {
    saving.value = false
  }
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="stack" data-testid="notification-prefs">
    <LoadingState v-if="loading" />
    <ErrorState v-else-if="failed || !draft" :message="t('notificationSettings.loadFailed')" @retry="load()" />

    <template v-else>
      <form class="stack" novalidate @submit.prevent="save">
        <BaseCard>
          <h2>{{ t('notificationSettings.categories.title') }}</h2>
          <p class="muted">{{ t('notificationSettings.categories.hint') }}</p>
          <div class="groups">
            <fieldset v-for="category in prefCategories" :key="category" class="group" :data-testid="`pref-group-${category}`">
              <legend class="group__legend">{{ t(`notificationSettings.categories.${category}.label`) }}</legend>
              <p class="muted small group__hint">{{ t(`notificationSettings.categories.${category}.hint`) }}</p>
              <PrefSwitch
                v-for="channel in channels"
                :key="channel"
                :model-value="draft.categories[category][channel]"
                :label="t(`notificationSettings.channels.${channel}`)"
                :hint="isLocked(category, channel) ? t('notificationSettings.systemLocked') : undefined"
                :disabled="isLocked(category, channel)"
                :testid="`pref-${category}-${channel}`"
                @update:model-value="setFlag(category, channel, $event)"
              />
            </fieldset>
          </div>
        </BaseCard>

        <BaseCard data-testid="pref-muted">
          <h2>{{ t('notificationSettings.muted.title') }}</h2>
          <p class="muted">{{ t('notificationSettings.muted.hint') }}</p>
          <p v-if="spacesFailed" class="error" role="alert" data-testid="pref-muted-failed">
            {{ t('notificationSettings.muted.loadFailed') }}
            <BaseButton variant="ghost" data-testid="pref-muted-retry" @click="loadSpaces">{{ t('states.retry') }}</BaseButton>
          </p>
          <p v-else-if="!spaces.length" class="muted" data-testid="pref-muted-none">{{ t('notificationSettings.muted.none') }}</p>
          <ul v-else class="spaces">
            <li v-for="space in spaces" :key="space.id">
              <PrefSwitch
                :model-value="isMuted(space.id)"
                :label="space.name"
                :hint="isMuted(space.id) ? t('notificationSettings.muted.isMuted') : undefined"
                :testid="`pref-mute-${space.id}`"
                @update:model-value="setMuted(space.id, $event)"
              />
            </li>
          </ul>
        </BaseCard>

        <BaseCard data-testid="pref-quiet">
          <h2>{{ t('notificationSettings.quiet.title') }}</h2>
          <p class="muted">{{ t('notificationSettings.quiet.hint') }}</p>
          <PrefSwitch v-model="draft.quietHours.enabled" :label="t('notificationSettings.quiet.enable')" testid="pref-quiet-enabled" @update:model-value="notice = ''" />
          <div v-if="draft.quietHours.enabled" class="quiet">
            <div class="field">
              <label for="quiet-start">{{ t('notificationSettings.quiet.start') }}</label>
              <input id="quiet-start" v-model="draft.quietHours.start" type="time" class="control" required data-testid="pref-quiet-start" :aria-invalid="showErrors && !!quietErrors.start" @input="notice = ''">
              <p v-if="showErrors && quietErrors.start" class="error" role="alert">{{ timeErrorText(quietErrors.start) }}</p>
            </div>
            <div class="field">
              <label for="quiet-end">{{ t('notificationSettings.quiet.end') }}</label>
              <input id="quiet-end" v-model="draft.quietHours.end" type="time" class="control" required data-testid="pref-quiet-end" :aria-invalid="showErrors && !!quietErrors.end" @input="notice = ''">
              <p v-if="showErrors && quietErrors.end" class="error" role="alert">{{ timeErrorText(quietErrors.end) }}</p>
            </div>
            <div class="field">
              <label for="quiet-zone">{{ t('notificationSettings.quiet.timeZone') }}</label>
              <select id="quiet-zone" v-model="draft.quietHours.timeZone" class="control" data-testid="pref-quiet-zone" @change="notice = ''">
                <option v-for="zone in zones" :key="zone" :value="zone">{{ zone }}</option>
              </select>
              <p v-if="showErrors && quietErrors.timeZone" class="error" role="alert">{{ t('notificationSettings.quiet.errors.timeZone') }}</p>
            </div>
            <p class="muted small">{{ t('notificationSettings.quiet.behaviour') }}</p>
          </div>
        </BaseCard>

        <div class="actions">
          <BaseButton type="submit" :loading="saving" :disabled="!dirty" data-testid="pref-save">{{ t('notificationSettings.save') }}</BaseButton>
          <span class="status" role="status" aria-live="polite" data-testid="pref-notice">{{ notice }}</span>
        </div>
        <p v-if="saveError" class="error" role="alert" data-testid="pref-error">{{ saveError }}</p>
      </form>

      <PushDevicesCard :available="draft.pushAvailable" />
    </template>
  </div>
</template>

<style scoped>
.stack { display: grid; gap: var(--space-5); }
.muted { margin: 0 0 var(--space-3); color: var(--text-muted); }
.small { font-size: 0.9rem; }
.groups { display: grid; gap: var(--space-4); }
.group { margin: 0; padding: var(--space-4); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface-2); min-width: 0; }
.group__legend { padding: 0 var(--space-2); font-weight: 700; }
.group__hint { margin-bottom: var(--space-2); }
.spaces { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-1); }
.quiet { display: grid; gap: var(--space-4); margin-top: var(--space-3); }
.field { display: grid; gap: var(--space-1); }
.field label { font-weight: 600; font-size: 0.9rem; }
.control { min-height: 44px; width: 100%; max-width: 100%; box-sizing: border-box; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; }
.control:focus-visible { outline: 3px solid var(--focus); outline-offset: 2px; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); align-items: center; }
.status { color: var(--text-muted); }
.error { margin: var(--space-1) 0 0; color: var(--danger); }
</style>
