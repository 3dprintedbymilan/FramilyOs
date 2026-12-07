<script setup lang="ts">
import type { ItemBody, ItemFormErrors, ListItem } from '~/utils/lists'
import { buildItemBody, hasErrors, itemToForm, validateItemForm } from '~/utils/lists'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{
  item: ListItem
  wishlist: boolean
  members: SpaceMember[]
  currency: string
  save: (body: ItemBody) => Promise<ItemFormErrors | null>
}>()
const emit = defineEmits<{ cancel: [] }>()

const { t, localeProperties } = useI18n()
const locale = computed(() => localeProperties.value.language ?? 'en')
const form = reactive(itemToForm(props.item, locale.value, props.currency))
const errors = ref<ItemFormErrors>({})
const serverErrors = ref<ItemFormErrors>({})
const busy = ref(false)
const textMessage = computed(() => (errors.value.text ? t(errors.value.text) : serverErrors.value.text ?? ''))

async function submit() {
  if (busy.value) return
  serverErrors.value = {}
  errors.value = validateItemForm(form, locale.value, props.currency, props.wishlist)
  if (hasErrors(errors.value)) {
    void nextTick(() => document.getElementById(`edit-${props.item.id}-text`)?.focus())
    return
  }
  busy.value = true
  try {
    const failed = await props.save(buildItemBody(form, locale.value, props.currency, props.wishlist))
    if (failed) serverErrors.value = failed
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="editor" novalidate data-testid="item-editor" @submit.prevent="submit" @keydown.esc="emit('cancel')">
    <div class="field">
      <label :for="`edit-${item.id}-text`" class="field__label">{{ t('lists.item.text') }}</label>
      <input :id="`edit-${item.id}-text`" v-model="form.text" class="field__input" type="text" maxlength="200" autocomplete="off" :aria-invalid="!!textMessage" :aria-describedby="textMessage ? `edit-${item.id}-text-error` : undefined" data-testid="edit-text">
      <p v-if="textMessage" :id="`edit-${item.id}-text-error`" class="field__error" role="alert">{{ textMessage }}</p>
    </div>
    <ListItemFields :form="form" :errors="errors" :server-errors="serverErrors" :id-prefix="`edit-${item.id}`" :wishlist="wishlist" :members="members" :currency="currency" />
    <div class="actions">
      <BaseButton type="submit" :loading="busy" data-testid="save-item">{{ t('common.save') }}</BaseButton>
      <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.editor { display: grid; gap: var(--space-3); padding: var(--space-3) 0; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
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
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); }
</style>
