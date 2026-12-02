<script setup lang="ts">
defineProps<{ label: string, hint?: string, disabled?: boolean, testid?: string }>()
const model = defineModel<boolean>({ default: false })
const id = useId()
</script>

<template>
  <label class="switch" :for="id" :class="{ 'switch--disabled': disabled }">
    <span class="switch__text">
      <span :id="`${id}-label`" class="switch__label">{{ label }}</span>
      <span v-if="hint" :id="`${id}-hint`" class="switch__hint">{{ hint }}</span>
    </span>
    <input
      :id="id"
      v-model="model"
      type="checkbox"
      role="switch"
      class="switch__input"
      :disabled="disabled"
      :data-testid="testid"
      :aria-labelledby="`${id}-label`"
      :aria-describedby="hint ? `${id}-hint` : undefined"
    >
    <span class="switch__track" aria-hidden="true" />
  </label>
</template>

<style scoped>
.switch { position: relative; display: flex; align-items: center; justify-content: space-between; gap: var(--space-4); min-height: 44px; padding: var(--space-1) 0; cursor: pointer; }
.switch--disabled { cursor: not-allowed; opacity: 0.7; }
.switch__text { display: grid; gap: 2px; min-width: 0; }
.switch__label { font-weight: 600; }
.switch__hint { color: var(--text-muted); font-size: 0.9rem; }
.switch__input { position: absolute; inset: 0; width: 100%; height: 100%; margin: 0; opacity: 0; cursor: inherit; }
.switch__track { position: relative; flex: none; width: 52px; height: 32px; border-radius: 999px; background: var(--surface-2); border: 2px solid var(--text-muted); transition: background 0.15s ease; }
.switch__track::after { content: ''; position: absolute; top: 3px; left: 3px; width: 22px; height: 22px; border-radius: 50%; background: var(--text-muted); transition: transform 0.15s ease, background 0.15s ease; }
.switch__input:checked + .switch__track { background: var(--accent); border-color: var(--accent); }
.switch__input:checked + .switch__track::after { transform: translateX(20px); background: var(--accent-contrast); }
.switch__input:focus-visible + .switch__track { outline: 3px solid var(--focus); outline-offset: 2px; }
@media (prefers-reduced-motion: reduce) {
  .switch__track, .switch__track::after { transition: none; }
}
</style>
