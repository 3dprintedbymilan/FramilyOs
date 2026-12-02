<script setup lang="ts">
import type { ItemFormErrors, ItemFormState } from '~/utils/lists'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{
  form: ItemFormState
  errors: ItemFormErrors
  serverErrors: ItemFormErrors
  idPrefix: string
  wishlist: boolean
  members: SpaceMember[]
  currency: string
}>()

const { t } = useI18n()
const message = (slot: keyof ItemFormErrors) => (props.errors[slot] ? t(props.errors[slot]!) : props.serverErrors[slot] ?? '')
const id = (name: string) => `${props.idPrefix}-${name}`
</script>

<template>
  <div class="fields">
    <div class="field">
      <label :for="id('note')" class="field__label">{{ t('lists.item.note') }}</label>
      <textarea :id="id('note')" v-model="form.note" class="field__input field__input--area" rows="2" maxlength="500" :aria-invalid="!!message('note')" :aria-describedby="message('note') ? id('note-error') : undefined" />
      <p v-if="message('note')" :id="id('note-error')" class="field__error" role="alert">{{ message('note') }}</p>
    </div>
    <div class="field">
      <label :for="id('url')" class="field__label">{{ t('lists.item.url') }}</label>
      <input :id="id('url')" v-model="form.url" class="field__input" type="url" inputmode="url" maxlength="500" autocomplete="off" placeholder="https://" :aria-invalid="!!message('url')" :aria-describedby="message('url') ? id('url-error') : undefined">
      <p v-if="message('url')" :id="id('url-error')" class="field__error" role="alert" data-testid="error-url">{{ message('url') }}</p>
    </div>
    <div v-if="wishlist" class="field">
      <label :for="id('price')" class="field__label">{{ t('lists.item.price', { currency }) }}</label>
      <input :id="id('price')" v-model="form.price" class="field__input" type="text" inputmode="decimal" autocomplete="off" :aria-invalid="!!message('price')" :aria-describedby="message('price') ? id('price-error') : undefined" data-testid="item-price">
      <p v-if="message('price')" :id="id('price-error')" class="field__error" role="alert" data-testid="error-price">{{ message('price') }}</p>
    </div>
    <div v-if="!wishlist" class="field">
      <label :for="id('assignee')" class="field__label">{{ t('lists.item.assignee') }}</label>
      <select :id="id('assignee')" v-model="form.assigneeUserId" class="field__input" data-testid="item-assignee">
        <option value="">{{ t('lists.item.unassigned') }}</option>
        <option v-for="member in members" :key="member.userId" :value="member.userId">{{ member.displayName }}</option>
      </select>
    </div>
    <div v-if="!wishlist" class="field">
      <label :for="id('due')" class="field__label">{{ t('lists.item.dueDate') }}</label>
      <input :id="id('due')" v-model="form.dueDate" class="field__input" type="date" :aria-invalid="!!message('dueDate')" :aria-describedby="message('dueDate') ? id('due-error') : undefined" data-testid="item-due">
      <p v-if="message('dueDate')" :id="id('due-error')" class="field__error" role="alert">{{ message('dueDate') }}</p>
    </div>
  </div>
</template>

<style scoped>
.fields { display: grid; gap: var(--space-3); }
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
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
</style>
