<script setup lang="ts">
defineProps<{ message?: string }>()
defineEmits<{ retry: [] }>()
</script>

<template>
  <div class="state" role="alert">
    <h2>{{ $t('states.errorTitle') }}</h2>
    <p>{{ message ?? $t('states.errorHint') }}</p>
    <BaseButton variant="secondary" @click="$emit('retry')">{{ $t('states.retry') }}</BaseButton>
  </div>
</template>

<style scoped>
.state { display: grid; justify-items: center; gap: var(--space-3); padding: var(--space-6); text-align: center; }
.state h2 { color: var(--danger); margin: 0; }
.state p { margin: 0; color: var(--text-muted); max-width: 40ch; }
</style>
