<script setup lang="ts">
import type { ListFormErrors, ListKind, ListSummary } from '~/utils/lists'
import { buildListBody, defaultListForm, hasErrors, isWishlist, listErrorKey, listKinds, mapListServerFields, validateListForm } from '~/utils/lists'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{ spaceId: string }>()
const emit = defineEmits<{ saved: [list: ListSummary] }>()

const { t } = useI18n()
const { user } = useAuth()
const listsApi = useListsApi(props.spaceId)

const form = reactive(defaultListForm('Checklist', user.value?.id ?? ''))
const errors = ref<ListFormErrors>({})
const serverErrors = ref<ListFormErrors>({})
const failure = ref('')
const busy = ref(false)
const members = ref<SpaceMember[]>([])
const membersLoaded = ref(false)

const message = (slot: keyof ListFormErrors) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')

async function loadMembers() {
  if (membersLoaded.value) return
  membersLoaded.value = true
  try {
    members.value = await listsApi.members()
  }
  catch {
    membersLoaded.value = false
  }
}

function setKind(kind: ListKind) {
  form.kind = kind
  if (isWishlist(kind)) void loadMembers()
}

async function submit() {
  if (busy.value) return
  failure.value = ''
  serverErrors.value = {}
  errors.value = validateListForm(form)
  if (hasErrors(errors.value)) {
    void nextTick(() => document.getElementById(errors.value.title ? 'list-title' : 'list-description')?.focus())
    return
  }
  busy.value = true
  try {
    emit('saved', await listsApi.create(buildListBody(form)))
  }
  catch (caught) {
    const error = toApiError(caught)
    serverErrors.value = mapListServerFields(error.fields)
    if (!hasErrors(serverErrors.value)) failure.value = t(listErrorKey(error, 'lists.form.saveFailed'))
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <BaseCard>
    <form class="form" novalidate data-testid="list-form" @submit.prevent="submit">
      <div class="field">
        <label for="list-title" class="field__label">{{ t('lists.form.title') }}</label>
        <input id="list-title" v-model="form.title" class="field__input" type="text" maxlength="80" autocomplete="off" :aria-invalid="!!message('title')" :aria-describedby="message('title') ? 'list-title-error' : undefined">
        <p v-if="message('title')" id="list-title-error" class="field__error" role="alert" data-testid="error-title">{{ message('title') }}</p>
      </div>

      <div class="field">
        <label for="list-description" class="field__label">{{ t('lists.form.description') }}</label>
        <textarea id="list-description" v-model="form.description" class="field__input field__input--area" rows="3" maxlength="300" :aria-invalid="!!message('description')" :aria-describedby="message('description') ? 'list-description-error' : undefined" />
        <p v-if="message('description')" id="list-description-error" class="field__error" role="alert">{{ message('description') }}</p>
      </div>

      <fieldset class="group">
        <legend class="field__label">{{ t('lists.form.kindLegend') }}</legend>
        <label v-for="kind in listKinds" :key="kind" class="choice">
          <input type="radio" name="list-kind" class="choice__box" :value="kind" :checked="form.kind === kind" :data-testid="`kind-${kind}`" @change="setKind(kind)">
          <span><strong>{{ t(`lists.kinds.${kind}`) }}</strong><span class="choice__hint">{{ t(`lists.kindHints.${kind}`) }}</span></span>
        </label>
      </fieldset>

      <div v-if="isWishlist(form.kind)" class="field">
        <label for="list-owner" class="field__label">{{ t('lists.form.wishlistOwner') }}</label>
        <select id="list-owner" v-model="form.wishlistOwnerUserId" class="field__input" data-testid="wishlist-owner">
          <option v-if="!members.length && user" :value="user.id">{{ user.displayName }}</option>
          <option v-for="member in members" :key="member.userId" :value="member.userId">{{ member.displayName }}</option>
        </select>
        <p class="field__hint">{{ t('lists.form.wishlistOwnerHint') }}</p>
      </div>

      <p v-if="failure" class="field__error" role="alert" data-testid="form-error">{{ failure }}</p>
      <div class="actions">
        <BaseButton type="submit" :loading="busy" data-testid="submit-list">{{ busy ? t('lists.form.saving') : t('lists.form.submit') }}</BaseButton>
        <NuxtLink :to="`/spaces/${spaceId}/lists`" class="cancel">{{ t('common.cancel') }}</NuxtLink>
      </div>
    </form>
  </BaseCard>
</template>

<style scoped>
.form { display: grid; gap: var(--space-4); max-width: 640px; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; padding: 0; }
.field__input {
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  font-size: 1rem;
  min-width: 0;
  width: 100%;
}
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__hint { margin: var(--space-1) 0 0; color: var(--text-muted); font-size: 0.85rem; }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.group { display: grid; gap: var(--space-2); border: 0; margin: 0; padding: 0; min-width: 0; }
.choice { display: flex; align-items: flex-start; gap: var(--space-3); min-height: 44px; padding: var(--space-2) 0; cursor: pointer; }
.choice__box { width: 24px; height: 24px; margin: 10px 0 0; accent-color: var(--accent); flex: none; }
.choice__hint { display: block; color: var(--text-muted); font-size: 0.85rem; }
.actions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.cancel { display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--space-3); }
</style>
