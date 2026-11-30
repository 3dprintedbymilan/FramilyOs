<script setup lang="ts">
const dialogOpen = ref(false)
const name = ref('')
const loading = ref(false)
const columns = [
  { key: 'space', label: 'Space' },
  { key: 'members', label: 'Members' },
]
const rows = [
  { space: 'Us', members: 2 },
  { space: 'The Crew', members: 8 },
]
</script>

<template>
  <div class="stack">
    <h1>Design system</h1>
    <BaseCard>
      <h2>Buttons and badges</h2>
      <div class="row">
        <BaseButton>Primary</BaseButton>
        <BaseButton variant="secondary">Secondary</BaseButton>
        <BaseButton variant="ghost">Ghost</BaseButton>
        <BaseButton :loading="loading" @click="loading = !loading">Loading</BaseButton>
      </div>
      <div class="row">
        <StatusBadge>Neutral</StatusBadge>
        <StatusBadge tone="success">Going</StatusBadge>
        <StatusBadge tone="warning">Maybe</StatusBadge>
        <StatusBadge tone="danger">Declined</StatusBadge>
      </div>
    </BaseCard>
    <BaseCard>
      <h2>Input and dialog</h2>
      <BaseInput v-model="name" label="Space name" :error="name === 'x' ? 'Too short' : undefined" />
      <BaseButton variant="secondary" @click="dialogOpen = true">Open dialog</BaseButton>
      <BaseDialog v-model="dialogOpen" title="Example dialog"><p>Dialogs trap focus and close with Escape.</p></BaseDialog>
    </BaseCard>
    <BaseCard>
      <h2>Table</h2>
      <BaseTable caption="Spaces" :columns="columns" :rows="rows" />
    </BaseCard>
    <BaseCard><LoadingState /></BaseCard>
    <BaseCard><EmptyState title="Nothing here yet" hint="Create your first space." /></BaseCard>
    <BaseCard><ErrorState /></BaseCard>
  </div>
</template>

<style scoped>
.stack { display: grid; gap: var(--space-5); }
.row { display: flex; flex-wrap: wrap; gap: var(--space-3); margin-bottom: var(--space-3); }
</style>
