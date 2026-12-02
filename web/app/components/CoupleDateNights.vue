<script setup lang="ts">
import { formatDateKey } from '~/utils/calendar'
import type { DateNightIdea, DateNightStatus, IdeaFormState, PlanFormState } from '~/utils/couple'
import { buildIdeaBody, buildPlanBody, coupleErrorKey, dateNightStatuses, defaultDurationMinutes, defaultIdeaForm, ideasByStatus, issueKey, maxIdeaLocation, maxIdeaNotes, maxIdeaTitle, ratingOptions, validateIdeaForm, validatePlanForm } from '~/utils/couple'
import { dayKeyOf, localTimeZone, timeZoneOptions, utcToZonedWall } from '~/utils/events'
import { formatMoney } from '~/utils/money'

const props = defineProps<{ spaceId: string, archived: boolean }>()

const { t, locale } = useAuthorText()
const coupleApi = useCoupleApi(props.spaceId)
const currency = 'EUR'

const ideas = ref<DateNightIdea[]>([])
const loading = ref(true)
const failed = ref(false)
const actionError = ref('')

async function load() {
  loading.value = true
  failed.value = false
  try {
    ideas.value = await coupleApi.dateNights()
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}
onMounted(() => void load())

const grouped = computed(() => ideasByStatus(ideas.value))
const sections: DateNightStatus[] = ['Planned', 'Idea', 'Done']

function upsert(idea: DateNightIdea) {
  ideas.value = ideas.value.some((existing) => existing.id === idea.id)
    ? ideas.value.map((existing) => (existing.id === idea.id ? idea : existing))
    : [idea, ...ideas.value]
}

/* ---------- random ---------- */
const random = ref<DateNightIdea | null>(null)
const randomEmpty = ref(false)
const picking = ref(false)

async function pickRandom() {
  picking.value = true
  actionError.value = ''
  try {
    random.value = await coupleApi.randomIdea()
    randomEmpty.value = !random.value
  }
  catch (caught) {
    actionError.value = t(coupleErrorKey(toApiError(caught)))
  }
  finally {
    picking.value = false
  }
}

/* ---------- add / edit ---------- */
const editing = ref<DateNightIdea | null>(null)
const adding = ref(false)
const formOpen = computed(() => adding.value || !!editing.value)
const form = reactive<IdeaFormState>(defaultIdeaForm())
const issues = ref<ReturnType<typeof validateIdeaForm>>({})
const serverErrors = ref<Record<string, string>>({})
const failure = ref('')
const busy = ref(false)

function openForm(idea: DateNightIdea | null) {
  editing.value = idea
  adding.value = !idea
  Object.assign(form, idea
    ? { title: idea.title, notes: idea.notes ?? '', location: idea.location ?? '', cost: idea.estimatedCostCents === null ? '' : (idea.estimatedCostCents / 100).toFixed(2).replace('.', locale.value.startsWith('nl') ? ',' : '.') }
    : defaultIdeaForm())
  issues.value = {}
  serverErrors.value = {}
  failure.value = ''
  void nextTick(() => document.getElementById('idea-title')?.focus())
}

function closeForm() {
  adding.value = false
  editing.value = null
}

const message = (field: keyof IdeaFormState) => (issues.value[field] ? t(issueKey(issues.value[field]), { max: field === 'title' ? maxIdeaTitle : field === 'notes' ? maxIdeaNotes : maxIdeaLocation }) : serverErrors.value[field] ?? '')

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  issues.value = validateIdeaForm(form, locale.value, currency)
  const first = Object.keys(issues.value)[0]
  if (first) {
    void nextTick(() => document.getElementById(`idea-${first}`)?.focus())
    return
  }
  busy.value = true
  try {
    const body = buildIdeaBody(form, locale.value, currency)
    upsert(editing.value ? await coupleApi.updateIdea(editing.value.id, body) : await coupleApi.createIdea(body))
    closeForm()
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = error.fields
    if (!Object.keys(error.fields).length) failure.value = t(coupleErrorKey(error, 'couple.dateNights.saveFailed'))
  }
  finally {
    busy.value = false
  }
}

/* ---------- plan ---------- */
const planTarget = ref<DateNightIdea | null>(null)
const planOpen = ref(false)
const plan = reactive<PlanFormState>({ start: '', timeZone: localTimeZone(), durationMinutes: String(defaultDurationMinutes) })
const planIssues = ref<ReturnType<typeof validatePlanForm>>({})
const planFailure = ref('')
const planBusy = ref(false)
const zones = computed(() => timeZoneOptions([plan.timeZone]))

function openPlan(idea: DateNightIdea) {
  planTarget.value = idea
  const zone = localTimeZone()
  const tomorrow = dayKeyOf(Date.now() + 86_400_000, zone)
  Object.assign(plan, { start: idea.plannedFor ? utcToZonedWall(idea.plannedFor, zone) : `${tomorrow}T19:00`, timeZone: zone, durationMinutes: String(defaultDurationMinutes) })
  planIssues.value = {}
  planFailure.value = ''
  planOpen.value = true
}

async function submitPlan() {
  if (!planTarget.value || planBusy.value) return
  planFailure.value = ''
  planIssues.value = validatePlanForm(plan)
  if (Object.keys(planIssues.value).length) return
  planBusy.value = true
  try {
    upsert(await coupleApi.planIdea(planTarget.value.id, buildPlanBody(plan)))
    planOpen.value = false
  }
  catch (caught) {
    planFailure.value = t(coupleErrorKey(toApiError(caught), 'couple.dateNights.planFailed'))
  }
  finally {
    planBusy.value = false
  }
}

/* ---------- done ---------- */
const doneTarget = ref<DateNightIdea | null>(null)
const doneOpen = ref(false)
const rating = ref<number | null>(null)
const doneBusy = ref(false)
const doneFailure = ref('')

function openDone(idea: DateNightIdea) {
  doneTarget.value = idea
  rating.value = null
  doneFailure.value = ''
  doneOpen.value = true
}

async function submitDone() {
  if (!doneTarget.value || doneBusy.value) return
  doneBusy.value = true
  doneFailure.value = ''
  try {
    upsert(await coupleApi.doneIdea(doneTarget.value.id, rating.value))
    doneOpen.value = false
  }
  catch (caught) {
    doneFailure.value = t(coupleErrorKey(toApiError(caught)))
  }
  finally {
    doneBusy.value = false
  }
}

/* ---------- delete ---------- */
const removing = ref<DateNightIdea | null>(null)
const removeOpen = ref(false)
const removeBusy = ref(false)

function askRemove(idea: DateNightIdea) {
  removing.value = idea
  removeOpen.value = true
}

async function confirmRemove() {
  const idea = removing.value
  if (!idea || removeBusy.value) return
  removeBusy.value = true
  try {
    await coupleApi.removeIdea(idea.id)
    ideas.value = ideas.value.filter((existing) => existing.id !== idea.id)
    if (random.value?.id === idea.id) random.value = null
  }
  catch (caught) {
    actionError.value = t(coupleErrorKey(toApiError(caught)))
  }
  finally {
    removeOpen.value = false
    removeBusy.value = false
  }
}

const when = (instant: string) => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }).format(new Date(instant))
const day = (key: string) => formatDateKey(key.slice(0, 10), locale.value)
</script>

<template>
  <div class="nights">
    <div class="cactions">
      <BaseButton v-if="!archived && !formOpen" data-testid="add-idea" @click="openForm(null)">{{ t('couple.dateNights.add') }}</BaseButton>
      <BaseButton variant="secondary" :loading="picking" data-testid="random-idea" @click="pickRandom">{{ t('couple.dateNights.random') }}</BaseButton>
    </div>

    <BaseCard v-if="random" class="random" role="status" data-testid="random-result">
      <p class="random__label">{{ t('couple.dateNights.randomLabel') }}</p>
      <p class="random__title">{{ random.title }}</p>
      <BaseButton v-if="!archived" variant="secondary" data-testid="random-plan" @click="openPlan(random)">{{ t('couple.dateNights.planThis') }}</BaseButton>
    </BaseCard>
    <p v-else-if="randomEmpty" class="cmuted" role="status" data-testid="random-none">{{ t('couple.dateNights.randomNone') }}</p>

    <BaseCard v-if="formOpen">
      <form class="cform" novalidate data-testid="idea-form" @submit.prevent="submit" @keydown.esc="closeForm">
        <h3>{{ editing ? t('couple.dateNights.edit') : t('couple.dateNights.add') }}</h3>
        <CoupleField id="idea-title" :label="t('couple.dateNights.fields.title')" :error="message('title')">
          <input id="idea-title" v-model="form.title" class="cfield__input" type="text" :maxlength="maxIdeaTitle" autocomplete="off" :aria-invalid="!!message('title')" :aria-describedby="message('title') ? 'idea-title-error' : undefined" data-testid="idea-title">
        </CoupleField>
        <CoupleField id="idea-location" :label="t('couple.dateNights.fields.location')" :error="message('location')">
          <input id="idea-location" v-model="form.location" class="cfield__input" type="text" :maxlength="maxIdeaLocation" autocomplete="off" :aria-invalid="!!message('location')" :aria-describedby="message('location') ? 'idea-location-error' : undefined" data-testid="idea-location">
        </CoupleField>
        <CoupleField id="idea-cost" :label="t('couple.dateNights.fields.cost')" :error="message('cost')">
          <input id="idea-cost" v-model="form.cost" class="cfield__input" type="text" inputmode="decimal" autocomplete="off" :aria-invalid="!!message('cost')" :aria-describedby="message('cost') ? 'idea-cost-error' : undefined" data-testid="idea-cost">
        </CoupleField>
        <CoupleField id="idea-notes" :label="t('couple.dateNights.fields.notes')" :error="message('notes')">
          <textarea id="idea-notes" v-model="form.notes" class="cfield__input cfield__input--area" rows="3" :maxlength="maxIdeaNotes" :aria-invalid="!!message('notes')" :aria-describedby="message('notes') ? 'idea-notes-error' : undefined" data-testid="idea-notes" />
        </CoupleField>
        <p v-if="failure" class="cfield__error" role="alert" data-testid="idea-error">{{ failure }}</p>
        <div class="cactions">
          <BaseButton type="submit" :loading="busy" data-testid="idea-submit">{{ t('common.save') }}</BaseButton>
          <BaseButton variant="secondary" @click="closeForm">{{ t('common.cancel') }}</BaseButton>
        </div>
      </form>
    </BaseCard>

    <p v-if="actionError" class="cfield__error" role="alert" data-testid="idea-action-error">{{ actionError }}</p>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="failed"><ErrorState :message="t('couple.loadFailed')" @retry="load" /></BaseCard>
    <BaseCard v-else-if="!ideas.length" data-testid="ideas-empty">
      <EmptyState :title="t('couple.dateNights.emptyTitle')" :hint="t('couple.dateNights.emptyHint')" />
    </BaseCard>
    <template v-else>
      <template v-for="status in sections" :key="status">
        <section v-if="grouped[status].length" :aria-labelledby="`nights-${status}`" :data-testid="`section-${status}`">
          <h3 :id="`nights-${status}`" class="section__title">{{ t(`couple.dateNights.sections.${status}`) }}</h3>
          <ul class="clist">
            <li v-for="idea in grouped[status]" :key="idea.id">
              <BaseCard class="idea" data-testid="idea">
                <p class="idea__title">{{ idea.title }}</p>
                <p v-if="idea.location" class="cmuted">{{ idea.location }}</p>
                <p v-if="idea.notes" class="idea__notes">{{ idea.notes }}</p>
                <p v-if="idea.estimatedCostCents !== null" class="cmuted">{{ t('couple.dateNights.cost', { amount: formatMoney(idea.estimatedCostCents, currency, locale) }) }}</p>
                <p v-if="idea.status === 'Planned' && idea.plannedFor" class="idea__when" data-testid="idea-when">{{ when(idea.plannedFor) }}</p>
                <p v-if="idea.status === 'Done' && idea.rating" class="cmuted" data-testid="idea-rating">{{ t('couple.dateNights.rated', { rating: idea.rating }) }}</p>
                <div v-if="!archived" class="cactions">
                  <BaseButton v-if="idea.status === 'Idea'" data-testid="plan-idea" :aria-label="t('couple.dateNights.planNamed', { title: idea.title })" @click="openPlan(idea)">{{ t('couple.dateNights.planAction') }}</BaseButton>
                  <BaseButton v-if="idea.status === 'Planned'" data-testid="done-idea" :aria-label="t('couple.dateNights.doneNamed', { title: idea.title })" @click="openDone(idea)">{{ t('couple.dateNights.doneAction') }}</BaseButton>
                  <BaseButton v-if="idea.status !== 'Done'" variant="secondary" data-testid="edit-idea" :aria-label="t('couple.dateNights.editNamed', { title: idea.title })" @click="openForm(idea)">{{ t('common.edit') }}</BaseButton>
                  <BaseButton variant="ghost" data-testid="delete-idea" :aria-label="t('couple.dateNights.deleteNamed', { title: idea.title })" @click="askRemove(idea)">{{ t('common.delete') }}</BaseButton>
                </div>
              </BaseCard>
            </li>
          </ul>
        </section>
      </template>
    </template>

    <BaseDialog v-model="planOpen" :title="t('couple.dateNights.planTitle', { title: planTarget?.title ?? '' })">
      <form class="cform" novalidate data-testid="plan-form" @submit.prevent="submitPlan">
        <CoupleField id="plan-start" :label="t('couple.dateNights.fields.start')" :error="planIssues.start ? t(issueKey(planIssues.start)) : ''">
          <input id="plan-start" v-model="plan.start" class="cfield__input" type="datetime-local" :aria-invalid="!!planIssues.start" :aria-describedby="planIssues.start ? 'plan-start-error' : undefined" data-testid="plan-start">
        </CoupleField>
        <CoupleField id="plan-zone" :label="t('couple.dateNights.fields.timeZone')" :error="planIssues.timeZone ? t(issueKey(planIssues.timeZone)) : ''">
          <select id="plan-zone" v-model="plan.timeZone" class="cfield__input" data-testid="plan-zone">
            <option v-for="zone in zones" :key="zone" :value="zone">{{ zone }}</option>
          </select>
        </CoupleField>
        <CoupleField id="plan-duration" :label="t('couple.dateNights.fields.duration')" :error="planIssues.durationMinutes ? t(issueKey(planIssues.durationMinutes)) : ''">
          <input id="plan-duration" v-model="plan.durationMinutes" class="cfield__input" type="number" inputmode="numeric" min="15" max="1440" step="15" :aria-invalid="!!planIssues.durationMinutes" :aria-describedby="planIssues.durationMinutes ? 'plan-duration-error' : undefined" data-testid="plan-duration">
        </CoupleField>
        <p class="cfield__hint">{{ t('couple.dateNights.planHint') }}</p>
        <p v-if="planFailure" class="cfield__error" role="alert" data-testid="plan-error">{{ planFailure }}</p>
      </form>
      <template #actions>
        <BaseButton variant="secondary" @click="planOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="planBusy" data-testid="plan-submit" @click="submitPlan">{{ t('couple.dateNights.planConfirm') }}</BaseButton>
      </template>
    </BaseDialog>

    <BaseDialog v-model="doneOpen" :title="t('couple.dateNights.doneTitle', { title: doneTarget?.title ?? '' })">
      <fieldset class="rating">
        <legend class="cfield__label">{{ t('couple.dateNights.ratingLegend') }}</legend>
        <div class="rating__options">
          <label v-for="value in ratingOptions" :key="value" class="rating__option">
            <input v-model="rating" type="radio" name="rating" :value="value" :data-testid="`rating-${value}`">
            <span>{{ value }}</span>
          </label>
        </div>
        <p class="cfield__hint">{{ t('couple.dateNights.ratingHint') }}</p>
      </fieldset>
      <p v-if="doneFailure" class="cfield__error" role="alert">{{ doneFailure }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="doneOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="doneBusy" data-testid="done-submit" @click="submitDone">{{ t('couple.dateNights.doneConfirm') }}</BaseButton>
      </template>
    </BaseDialog>

    <BaseDialog v-model="removeOpen" :title="t('couple.dateNights.deleteTitle')">
      <p>{{ t('couple.dateNights.deleteBody', { title: removing?.title ?? '' }) }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="removeOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="removeBusy" data-testid="confirm-delete-idea" @click="confirmRemove">{{ t('common.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.nights { display: grid; gap: var(--space-4); }
h3 { margin: 0; font-size: 1.05rem; }
.section__title { margin: 0 0 var(--space-2); color: var(--text-muted); }
.idea { display: grid; gap: var(--space-2); }
.idea p { margin: 0; }
.idea__title { font-weight: 700; overflow-wrap: anywhere; }
.idea__notes { white-space: pre-wrap; overflow-wrap: anywhere; }
.idea__when { font-weight: 600; }
.random { display: grid; gap: var(--space-2); justify-items: start; }
.random p { margin: 0; }
.random__label { color: var(--text-muted); font-size: 0.85rem; }
.random__title { font-size: 1.2rem; font-weight: 800; overflow-wrap: anywhere; }
.rating { border: 0; margin: 0; padding: 0; min-width: 0; display: grid; gap: var(--space-2); }
.rating__options { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.rating__option { display: inline-flex; align-items: center; gap: var(--space-2); min-height: 44px; min-width: 44px; padding: 0 var(--space-3); border: 1px solid var(--border); border-radius: var(--radius-md); cursor: pointer; }
.rating__option input { width: 20px; height: 20px; margin: 0; accent-color: var(--accent); }
</style>
