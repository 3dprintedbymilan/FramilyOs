<script setup lang="ts">
import { spaceTypes, type SpaceDetail, type SpaceType } from '~/utils/spaces'

const { t } = useI18n()
useHead({ title: t('spaces.createTitle') })

const api = useApi()
const name = ref('')
const description = ref('')
const type = ref<SpaceType>('Friends')
const loading = ref(false)
const fields = ref<Record<string, string>>({})
const error = ref('')

async function submit() {
  loading.value = true
  fields.value = {}
  error.value = ''
  try {
    const created = await api.post<SpaceDetail>('/api/spaces', {
      name: name.value.trim(),
      type: type.value,
      description: description.value.trim() || null,
    })
    await navigateTo(`/spaces/${created.id}`)
  }
  catch (caught) {
    const apiError = toApiError(caught)
    fields.value = apiError.fields
    if (!Object.keys(apiError.fields).length) {
      error.value = t('auth.errors.generic')
    }
  }
  finally {
    loading.value = false
  }
}
</script>

<template>
  <div class="page">
    <NuxtLink to="/spaces" class="back">{{ t('spaces.backToSpaces') }}</NuxtLink>
    <h1>{{ t('spaces.createTitle') }}</h1>
    <BaseCard>
      <form class="form" @submit.prevent="submit">
        <BaseInput v-model="name" :label="t('spaces.fields.name')" :error="fields.name" />
        <fieldset class="types">
          <legend>{{ t('spaces.fields.type') }}</legend>
          <label v-for="option in spaceTypes" :key="option" class="type" :class="{ 'type--selected': type === option }">
            <input v-model="type" type="radio" name="space-type" :value="option">
            <span class="type__text">
              <span class="type__name">{{ t(`spaces.types.${option}.name`) }}</span>
              <span class="type__desc">{{ t(`spaces.types.${option}.description`) }}</span>
            </span>
          </label>
          <p v-if="fields.type" class="error" role="alert">{{ fields.type }}</p>
        </fieldset>
        <div class="field">
          <label for="space-description">{{ t('spaces.fields.description') }}</label>
          <textarea
            id="space-description"
            v-model="description"
            class="textarea"
            rows="3"
            maxlength="300"
            :aria-invalid="!!fields.description"
          />
          <p v-if="fields.description" class="error" role="alert">{{ fields.description }}</p>
        </div>
        <p v-if="error" class="error" role="alert">{{ error }}</p>
        <div class="actions">
          <BaseButton type="submit" :loading="loading">{{ t('spaces.createAction') }}</BaseButton>
          <BaseButton variant="secondary" @click="navigateTo('/spaces')">{{ t('common.cancel') }}</BaseButton>
        </div>
      </form>
    </BaseCard>
  </div>
</template>

<style scoped>
.page { display: grid; gap: var(--space-4); max-width: 640px; }
.back { display: inline-flex; align-items: center; min-height: 44px; justify-self: start; color: var(--text-muted); font-size: 0.9rem; }
h1 { margin: 0; }
.form { display: grid; gap: var(--space-4); }
.types { border: 0; padding: 0; margin: 0; display: grid; gap: var(--space-2); }
.types legend { font-weight: 600; font-size: 0.9rem; margin-bottom: var(--space-2); padding: 0; }
.type {
  display: flex;
  gap: var(--space-3);
  align-items: flex-start;
  padding: var(--space-3);
  border: 1px solid var(--border);
  border-radius: var(--radius-md);
  background: var(--surface-2);
  cursor: pointer;
}
.type--selected { border-color: var(--accent); }
.type input { flex: none; margin-top: 4px; width: 20px; height: 20px; accent-color: var(--accent); }
.type__text { display: grid; }
.type__name { font-weight: 700; }
.type__desc { color: var(--text-muted); font-size: 0.9rem; }
.field { display: grid; gap: var(--space-1); }
.field label { font-weight: 600; font-size: 0.9rem; }
.textarea { padding: var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; resize: vertical; }
.error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); }
</style>
