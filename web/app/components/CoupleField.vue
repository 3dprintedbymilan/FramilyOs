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
