<script setup lang="ts">
import type { CalendarFeed } from '~/utils/calendar'

const { t } = useI18n()
const feedApi = useCalendarFeedApi()

const feed = ref<CalendarFeed | null>(null)
const loading = ref(true)
const failed = ref(false)
const busy = ref<'' | 'create' | 'rotate' | 'revoke'>('')
const actionError = ref('')
const notice = ref('')
const input = ref<HTMLInputElement | null>(null)
const rotateOpen = ref(false)

const url = computed(() => {
  const raw = feed.value?.url
  if (!raw) return ''
  return import.meta.client ? absoluteFeedUrl(raw, window.location.origin) : raw
})
const active = computed(() => !!feed.value?.enabled && !!url.value)

async function load() {
  loading.value = true
  failed.value = false
  try {
    feed.value = await feedApi.get()
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function create(kind: 'create' | 'rotate') {
  if (busy.value) return
  busy.value = kind
  actionError.value = ''
  notice.value = ''
  try {
    feed.value = await feedApi.create()
    rotateOpen.value = false
    notice.value = t(kind === 'rotate' ? 'calendar.feed.rotated' : 'calendar.feed.enabledNotice')
  }
  catch {
    actionError.value = t('calendar.feed.actionFailed')
  }
  finally {
    busy.value = ''
  }
}

async function revoke() {
  if (busy.value) return
  busy.value = 'revoke'
  actionError.value = ''
  notice.value = ''
  try {
    await feedApi.revoke()
    feed.value = { url: null, enabled: false }
    notice.value = t('calendar.feed.revoked')
  }
  catch {
    actionError.value = t('calendar.feed.actionFailed')
  }
  finally {
    busy.value = ''
  }
}

async function copy() {
  actionError.value = ''
  notice.value = ''
  try {
    await navigator.clipboard.writeText(url.value)
    notice.value = t('calendar.feed.copied')
  }
  catch {
    input.value?.focus()
    input.value?.select()
    notice.value = t('calendar.feed.copyManual')
  }
}

onMounted(() => {
  void load()
})
</script>

<template>
  <BaseCard data-testid="calendar-feed">
    <h2>{{ t('calendar.feed.title') }}</h2>
    <p class="muted">{{ t('calendar.feed.hint') }}</p>

    <LoadingState v-if="loading" />
    <ErrorState v-else-if="failed" :message="t('calendar.feed.loadFailed')" @retry="load" />
    <template v-else>
      <div v-if="active" class="stack">
        <div class="field">
          <label for="feed-url" class="field__label">{{ t('calendar.feed.linkLabel') }}</label>
          <input id="feed-url" ref="input" class="field__input" type="text" readonly :value="url" autocomplete="off" spellcheck="false" data-testid="feed-url" @focus="($event.target as HTMLInputElement).select()">
        </div>
        <div class="actions">
          <BaseButton data-testid="feed-copy" @click="copy">{{ t('calendar.feed.copy') }}</BaseButton>
          <a class="tap-link" :href="webcalUrl(url)" data-testid="feed-webcal">{{ t('calendar.feed.webcal') }}</a>
        </div>
        <div class="actions">
          <BaseButton variant="secondary" data-testid="feed-rotate" @click="rotateOpen = true">{{ t('calendar.feed.rotate') }}</BaseButton>
          <BaseButton variant="secondary" :loading="busy === 'revoke'" data-testid="feed-revoke" @click="revoke">{{ t('calendar.feed.turnOff') }}</BaseButton>
        </div>
        <p class="muted warn">{{ t('calendar.feed.secretWarning') }}</p>
      </div>
      <div v-else class="stack">
        <p class="muted" data-testid="feed-off">{{ t('calendar.feed.off') }}</p>
        <div class="actions">
          <BaseButton :loading="busy === 'create'" data-testid="feed-enable" @click="create('create')">{{ t('calendar.feed.turnOn') }}</BaseButton>
        </div>
      </div>

      <p class="status" role="status" aria-live="polite" data-testid="feed-notice">{{ notice }}</p>
      <p v-if="actionError" class="error" role="alert" data-testid="feed-error">{{ actionError }}</p>

      <details class="help">
        <summary>{{ t('calendar.feed.helpTitle') }}</summary>
        <ul>
          <li>{{ t('calendar.feed.helpApple') }}</li>
          <li>{{ t('calendar.feed.helpGoogle') }}</li>
          <li>{{ t('calendar.feed.helpOutlook') }}</li>
        </ul>
        <p v-if="active" class="links">
          <a class="tap-link" :href="googleSubscribeUrl(url)" target="_blank" rel="noopener noreferrer">{{ t('calendar.feed.addGoogle') }}</a>
          <a class="tap-link" :href="outlookSubscribeUrl(url)" target="_blank" rel="noopener noreferrer">{{ t('calendar.feed.addOutlook') }}</a>
        </p>
      </details>
    </template>

    <BaseDialog v-model="rotateOpen" :title="t('calendar.feed.rotateTitle')">
      <p>{{ t('calendar.feed.rotateHint') }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="feed-rotate-cancel" @click="rotateOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="busy === 'rotate'" data-testid="feed-rotate-confirm" @click="create('rotate')">{{ t('calendar.feed.rotate') }}</BaseButton>
      </template>
    </BaseDialog>
  </BaseCard>
</template>

<style scoped>
.muted { margin: 0 0 var(--space-3); color: var(--text-muted); }
.warn { margin: 0; font-size: 0.9rem; }
.stack { display: grid; gap: var(--space-3); }
.field { display: grid; gap: var(--space-1); }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; font-size: 1rem; min-width: 0; width: 100%; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); align-items: center; }
.status { margin: var(--space-2) 0 0; min-height: 1.2em; color: var(--text-muted); }
.error { margin: var(--space-2) 0 0; color: var(--danger); }
.help { margin-top: var(--space-3); }
.help summary { min-height: 44px; display: flex; align-items: center; cursor: pointer; font-weight: 600; }
.help ul { margin: 0 0 var(--space-3); padding-left: var(--space-5); color: var(--text-muted); display: grid; gap: var(--space-2); }
.links { display: flex; flex-wrap: wrap; gap: var(--space-4); margin: 0; }
</style>
