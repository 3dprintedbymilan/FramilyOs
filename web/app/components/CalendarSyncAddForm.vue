<script setup lang="ts">
import type { CalendarConnection, FieldIssue } from '~/utils/calendarSync'

const props = defineProps<{ provider: 'icloud' | 'ics' }>()
const emit = defineEmits<{ added: [connection: CalendarConnection], close: [] }>()

const { t } = useI18n()
const syncApi = useCalendarSyncApi()

const appleId = ref('')
const appPassword = ref('')
const url = ref('')
const label = ref('')
const submitting = ref(false)
const error = ref('')
const issues = ref<{ appleId?: FieldIssue, appPassword?: FieldIssue, url?: FieldIssue, name?: FieldIssue }>({})
const ids = { appleId: useId(), appPassword: useId(), url: useId(), name: useId() }
const firstField = ref<HTMLInputElement | null>(null)

const issueText = (scope: string, issue?: FieldIssue) => (issue ? t(`calendar.sync.form.issues.${scope}.${issue}`) : '')

function failureText(caught: unknown): string {
  const { status, code } = toApiError(caught)
  if (props.provider === 'icloud') {
    if (status === 401 || status === 403 || code === 'invalid_credentials') return t('calendar.sync.form.icloud.rejected')
  }
  else if (status === 400 || status === 422 || code === 'invalid_url' || code === 'blocked_url') {
    return t('calendar.sync.form.ics.rejected')
  }
  if (status === 409) return t('calendar.sync.form.duplicate')
  return t('calendar.sync.actionFailed')
}

async function submit() {
  if (submitting.value) return
  error.value = ''
  issues.value = props.provider === 'icloud' ? validateIcloud(appleId.value, appPassword.value) : validateIcs(url.value, label.value)
  if (Object.keys(issues.value).length) return
  submitting.value = true
  const password = appPassword.value
  appPassword.value = ''
  try {
    const connection = props.provider === 'icloud'
      ? await syncApi.connectIcloud(appleId.value.trim(), password)
      : await syncApi.connectIcs(normalizeIcsUrl(url.value), label.value.trim())
    appleId.value = ''
    url.value = ''
    label.value = ''
    emit('added', connection)
  }
  catch (caught) {
    error.value = failureText(caught)
  }
  finally {
    submitting.value = false
  }
}

onMounted(() => firstField.value?.focus())
onBeforeUnmount(() => { appPassword.value = '' })
</script>

<template>
  <form class="form" novalidate :aria-busy="submitting" :data-testid="`sync-form-${provider}`" @submit.prevent="submit">
    <h3 class="form__title">{{ t(`calendar.sync.form.${provider}.title`) }}</h3>

    <template v-if="provider === 'icloud'">
      <div class="how" data-testid="icloud-howto">
        <p class="how__lead">{{ t('calendar.sync.form.icloud.howLead') }}</p>
        <ol class="how__steps">
          <li>{{ t('calendar.sync.form.icloud.step1') }}</li>
          <li>{{ t('calendar.sync.form.icloud.step2') }}</li>
          <li>{{ t('calendar.sync.form.icloud.step3') }}</li>
        </ol>
        <a class="how__link" href="https://appleid.apple.com" target="_blank" rel="noopener noreferrer" data-testid="icloud-link">{{ t('calendar.sync.form.icloud.open') }}</a>
      </div>
      <div class="field">
        <label :for="ids.appleId" class="field__label">{{ t('calendar.sync.form.icloud.appleId') }}</label>
        <input
          :id="ids.appleId"
          ref="firstField"
          v-model="appleId"
          class="field__input"
          type="email"
          inputmode="email"
          autocomplete="username"
          autocapitalize="off"
          spellcheck="false"
          :aria-invalid="!!issues.appleId"
          :aria-describedby="issues.appleId ? `${ids.appleId}-e` : undefined"
          data-testid="icloud-apple-id"
        >
        <p v-if="issues.appleId" :id="`${ids.appleId}-e`" class="field__error" role="alert">{{ issueText('appleId', issues.appleId) }}</p>
      </div>
      <div class="field">
        <label :for="ids.appPassword" class="field__label">{{ t('calendar.sync.form.icloud.appPassword') }}</label>
        <input
          :id="ids.appPassword"
          v-model="appPassword"
          class="field__input"
          type="password"
          autocomplete="off"
          autocapitalize="off"
          spellcheck="false"
          :aria-invalid="!!issues.appPassword"
          :aria-describedby="`${ids.appPassword}-h${issues.appPassword ? ` ${ids.appPassword}-e` : ''}`"
          data-testid="icloud-app-password"
        >
        <p :id="`${ids.appPassword}-h`" class="muted small">{{ t('calendar.sync.form.icloud.appPasswordHint') }}</p>
        <p v-if="issues.appPassword" :id="`${ids.appPassword}-e`" class="field__error" role="alert">{{ issueText('appPassword', issues.appPassword) }}</p>
      </div>
    </template>

    <template v-else>
      <p class="muted">{{ t('calendar.sync.form.ics.lead') }}</p>
      <div class="field">
        <label :for="ids.url" class="field__label">{{ t('calendar.sync.form.ics.url') }}</label>
        <input
          :id="ids.url"
          ref="firstField"
          v-model="url"
          class="field__input"
          type="url"
          inputmode="url"
          autocomplete="off"
          autocapitalize="off"
          spellcheck="false"
          placeholder="https://"
          :aria-invalid="!!issues.url"
          :aria-describedby="issues.url ? `${ids.url}-e` : undefined"
          data-testid="ics-url"
        >
        <p v-if="issues.url" :id="`${ids.url}-e`" class="field__error" role="alert">{{ issueText('url', issues.url) }}</p>
      </div>
      <div class="field">
        <label :for="ids.name" class="field__label">{{ t('calendar.sync.form.ics.name') }}</label>
        <input
          :id="ids.name"
          v-model="label"
          class="field__input"
          type="text"
          autocomplete="off"
          :maxlength="80"
          :aria-invalid="!!issues.name"
          :aria-describedby="issues.name ? `${ids.name}-e` : undefined"
          data-testid="ics-name"
        >
        <p v-if="issues.name" :id="`${ids.name}-e`" class="field__error" role="alert">{{ issueText('name', issues.name) }}</p>
      </div>
      <p class="muted small">{{ t('calendar.sync.form.ics.readOnly') }}</p>
    </template>

    <p v-if="error" class="error" role="alert" data-testid="sync-form-error">{{ error }}</p>
    <div class="actions">
      <BaseButton type="submit" :loading="submitting" data-testid="sync-form-submit">{{ t('calendar.sync.form.submit') }}</BaseButton>
      <BaseButton variant="secondary" type="button" data-testid="sync-form-cancel" @click="emit('close')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.form { display: grid; gap: var(--space-3); padding: var(--space-4); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface-2); margin-bottom: var(--space-4); }
.form__title { margin: 0; }
.how { display: grid; gap: var(--space-2); }
.how__lead { margin: 0; }
.how__steps { margin: 0; padding-left: 1.4em; display: grid; gap: var(--space-1); }
.how__link { display: inline-flex; align-items: center; min-height: 44px; font-weight: 600; color: var(--accent); }
.field { display: grid; gap: var(--space-1); }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface); color: var(--text); font: inherit; font-size: 1rem; width: 100%; box-sizing: border-box; }
.field__error { margin: 0; color: var(--danger); font-size: 0.9rem; }
.muted { margin: 0; color: var(--text-muted); }
.small { font-size: 0.9rem; }
.error { margin: 0; color: var(--danger); }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); }
</style>
