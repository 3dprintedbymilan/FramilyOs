<template>
  <div class="state" role="status" aria-live="polite">
    <span class="state__spinner" aria-hidden="true" />
    <p>{{ $t('states.loading') }}</p>
  </div>
</template>

<style scoped>
.state { display: grid; place-items: center; gap: var(--space-3); padding: var(--space-6); color: var(--text-muted); }
.state__spinner {
  width: 28px;
  height: 28px;
  border: 3px solid var(--border);
  border-top-color: var(--accent);
  border-radius: 50%;
  animation: spin 0.9s linear infinite;
}
@keyframes spin { to { transform: rotate(360deg); } }
</style>
