<script setup lang="ts">
withDefaults(defineProps<{
  variant?: 'primary' | 'secondary' | 'ghost'
  loading?: boolean
  disabled?: boolean
  type?: 'button' | 'submit'
}>(), { variant: 'primary', loading: false, disabled: false, type: 'button' })
</script>

<template>
  <button :type="type" class="btn" :class="`btn--${variant}`" :disabled="loading || disabled" :aria-busy="loading">
    <span v-if="loading" class="btn__spinner" aria-hidden="true" />
    <slot />
  </button>
</template>

<style scoped>
.btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: var(--space-2);
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  border: 1px solid transparent;
  font: inherit;
  font-weight: 600;
  cursor: pointer;
}
.btn--primary { background: var(--accent); color: var(--accent-contrast); }
.btn--secondary { background: var(--surface-2); color: var(--text); border-color: var(--border); }
.btn--ghost { background: transparent; color: var(--text); }
.btn:disabled { opacity: 0.6; cursor: progress; }
.btn__spinner {
  width: 14px;
  height: 14px;
  border: 2px solid currentcolor;
  border-right-color: transparent;
  border-radius: 50%;
  animation: spin 0.8s linear infinite;
}
@keyframes spin { to { transform: rotate(360deg); } }
</style>
