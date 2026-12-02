<script setup lang="ts">
defineProps<{ id: string, label: string, error?: string, hint?: string }>()
</script>

<template>
  <div class="cfield">
    <label :for="id" class="cfield__label">{{ label }}</label>
    <slot />
    <p v-if="hint" :id="`${id}-hint`" class="cfield__hint">{{ hint }}</p>
    <p v-if="error" :id="`${id}-error`" class="cfield__error" role="alert">{{ error }}</p>
  </div>
</template>

<style>
.cform { display: grid; gap: var(--space-4); max-width: 640px; }
.cfield { display: grid; gap: var(--space-1); min-width: 0; }
.cfield__label { font-weight: 600; font-size: 0.9rem; }
.cfield__input {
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
.cfield__input--area { padding: var(--space-3); resize: vertical; }
.cfield__input[aria-invalid='true'] { border-color: var(--danger); }
.cfield__hint { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.cfield__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.cchoice { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; cursor: pointer; }
.cchoice input { width: 24px; height: 24px; margin: 0; accent-color: var(--accent); flex: none; }
.cactions { display: flex; flex-wrap: wrap; align-items: center; gap: var(--space-3); }
.cbtn-link {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  background: var(--accent);
  color: var(--accent-contrast);
  font-weight: 600;
  text-decoration: none;
}
.cmuted { color: var(--text-muted); margin: 0; }
.clist { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
</style>
