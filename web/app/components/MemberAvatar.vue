<script setup lang="ts">
const props = defineProps<{ name: string }>()
const initial = computed(() => memberInitial(props.name))
</script>

<template>
  <span class="avatar" :title="name" role="img" :aria-label="name">{{ initial }}</span>
</template>

<style scoped>
.avatar {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 32px;
  height: 32px;
  border-radius: 50%;
  background: var(--surface-2);
  color: var(--accent);
  border: 2px solid var(--surface);
  font-weight: 700;
  font-size: 0.85rem;
  flex: none;
}
</style>
