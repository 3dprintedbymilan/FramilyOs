<script setup lang="ts">
defineProps<{ title: string, hint?: string }>()
</script>

<template>
  <div class="state">
    <h2>{{ title }}</h2>
    <p v-if="hint">{{ hint }}</p>
    <slot />
  </div>
</template>

<style scoped>
.state { display: grid; justify-items: center; gap: var(--space-2); padding: var(--space-6); text-align: center; color: var(--text-muted); }
.state h2 { color: var(--text); margin: 0; }
.state p { margin: 0; max-width: 40ch; }
</style>
