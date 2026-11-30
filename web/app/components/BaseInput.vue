<script setup lang="ts">
const props = defineProps<{
  label: string
  error?: string
  type?: string
  placeholder?: string
}>()
const model = defineModel<string>({ default: '' })
const id = useId()
const errorId = computed(() => (props.error ? `${id}-error` : undefined))
</script>

<template>
  <div class="field">
    <label :for="id" class="field__label">{{ label }}</label>
    <input
      :id="id"
      v-model="model"
      class="field__input"
      :type="type ?? 'text'"
      :placeholder="placeholder"
      :aria-invalid="!!error"
      :aria-describedby="errorId"
    >
    <p v-if="error" :id="errorId" class="field__error" role="alert">{{ error }}</p>
  </div>
</template>

<style scoped>
.field { display: grid; gap: var(--space-1); }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input {
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
}
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
</style>
