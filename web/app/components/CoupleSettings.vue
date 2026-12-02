<script setup lang="ts">
import type { InfoFormState, RelationshipInfo } from '~/utils/couple'
import { buildInfoBody, coupleErrorKey, infoToForm, issueKey, maxNickname, normalizeInfo, validateInfoForm } from '~/utils/couple'
import { dayKeyOf, localTimeZone } from '~/utils/events'

const props = defineProps<{ spaceId: string, archived: boolean }>()

const { t } = useI18n()
const coupleApi = useCoupleApi(props.spaceId)

const info = ref<RelationshipInfo | null>(null)
const loading = ref(true)
const failed = ref(false)
const form = reactive<InfoFormState>({ startDate: '', nickname: '' })
const issues = ref<ReturnType<typeof validateInfoForm>>({})
const serverErrors = ref<Record<string, string>>({})
const failure = ref('')
const saved = ref(false)
const busy = ref(false)
const today = computed(() => dayKeyOf(Date.now(), localTimeZone()))

async function load() {
  loading.value = true
  failed.value = false
  try {
    info.value = normalizeInfo(await coupleApi.info())
    Object.assign(form, infoToForm(info.value))
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}
onMounted(() => void load())

const message = (field: keyof InfoFormState) => (issues.value[field] ? t(issueKey(issues.value[field]), { max: maxNickname }) : serverErrors.value[field] ?? '')

async function save() {
  if (busy.value) return
  failure.value = ''
  saved.value = false
  serverErrors.value = {}
  issues.value = validateInfoForm(form, today.value)
  const first = Object.keys(issues.value)[0]
  if (first) {
    void nextTick(() => document.getElementById(`info-${first}`)?.focus())
    return
  }
  busy.value = true
  try {
    info.value = normalizeInfo(await coupleApi.updateInfo(buildInfoBody(form)))
    Object.assign(form, infoToForm(info.value))
    saved.value = true
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = error.fields
    if (!Object.keys(error.fields).length) failure.value = t(coupleErrorKey(error, 'couple.settings.saveFailed'))
  }
  finally {
    busy.value = false
  }
}

const endOpen = ref(false)
const understood = ref(false)
const ending = ref(false)
const endFailure = ref('')

function askEnd() {
  understood.value = false
  endFailure.value = ''
  endOpen.value = true
}

async function confirmEnd() {
  if (!understood.value || ending.value) return
  ending.value = true
  endFailure.value = ''
  try {
    await coupleApi.end()
    endOpen.value = false
    await navigateTo(`/spaces/${encodeURIComponent(props.spaceId)}/couple`)
  }
  catch (caught) {
    endFailure.value = t(coupleErrorKey(toApiError(caught), 'couple.settings.end.failed'))
  }
  finally {
    ending.value = false
  }
}
</script>

<template>
  <LoadingState v-if="loading" />
  <BaseCard v-else-if="failed"><ErrorState :message="t('couple.loadFailed')" @retry="load" /></BaseCard>
  <div v-else class="settings">
    <BaseCard>
      <form class="cform" novalidate data-testid="info-form" @submit.prevent="save">
        <h3>{{ t('couple.settings.infoTitle') }}</h3>
        <CoupleField id="info-startDate" :label="t('couple.settings.startDate')" :hint="t('couple.settings.startDateHint')" :error="message('startDate')">
          <input id="info-startDate" v-model="form.startDate" class="cfield__input" type="date" :max="today" :disabled="archived" :aria-invalid="!!message('startDate')" :aria-describedby="[message('startDate') ? 'info-startDate-error' : '', 'info-startDate-hint'].filter(Boolean).join(' ')" data-testid="start-date">
        </CoupleField>
        <CoupleField id="info-nickname" :label="t('couple.settings.nickname')" :hint="t('couple.settings.nicknameHint')" :error="message('nickname')">
          <input id="info-nickname" v-model="form.nickname" class="cfield__input" type="text" :maxlength="maxNickname" autocomplete="off" :disabled="archived" :aria-invalid="!!message('nickname')" :aria-describedby="[message('nickname') ? 'info-nickname-error' : '', 'info-nickname-hint'].filter(Boolean).join(' ')" data-testid="nickname">
        </CoupleField>
        <p v-if="failure" class="cfield__error" role="alert" data-testid="info-error">{{ failure }}</p>
        <p v-if="saved" class="saved" role="status" data-testid="info-saved">{{ t('couple.settings.saved') }}</p>
        <div v-if="!archived" class="cactions">
          <BaseButton type="submit" :loading="busy" data-testid="info-submit">{{ t('common.save') }}</BaseButton>
        </div>
      </form>
    </BaseCard>

    <BaseCard v-if="!archived" class="danger" data-testid="end-card">
      <h3>{{ t('couple.settings.end.title') }}</h3>
      <p class="cmuted">{{ t('couple.settings.end.intro') }}</p>
      <BaseButton variant="secondary" data-testid="end-open" @click="askEnd">{{ t('couple.settings.end.action') }}</BaseButton>
    </BaseCard>

    <BaseDialog v-model="endOpen" :title="t('couple.settings.end.confirmTitle')">
      <p>{{ t('couple.settings.end.consequencesIntro') }}</p>
      <ul class="consequences" data-testid="end-consequences">
        <li>{{ t('couple.settings.end.c1') }}</li>
        <li>{{ t('couple.settings.end.c2') }}</li>
        <li>{{ t('couple.settings.end.c3') }}</li>
        <li>{{ t('couple.settings.end.c4') }}</li>
      </ul>
      <label class="cchoice">
        <input v-model="understood" type="checkbox" data-testid="end-understood">
        <span>{{ t('couple.settings.end.understood') }}</span>
      </label>
      <p v-if="endFailure" class="cfield__error" role="alert" data-testid="end-error">{{ endFailure }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="end-cancel" @click="endOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :disabled="!understood" :loading="ending" data-testid="end-confirm" @click="confirmEnd">{{ t('couple.settings.end.confirm') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.settings { display: grid; gap: var(--space-4); }
h3 { margin: 0 0 var(--space-2); font-size: 1.05rem; }
.cform h3 { margin: 0; }
.saved { margin: 0; color: var(--success, var(--accent)); font-weight: 600; }
.danger { display: grid; gap: var(--space-2); justify-items: start; border-color: var(--danger); }
.danger p { margin: 0; }
.consequences { margin: 0 0 var(--space-3); padding-left: var(--space-5); display: grid; gap: var(--space-1); }
</style>
