<script setup lang="ts">
defineProps<{
  caption: string
  columns: { key: string, label: string }[]
  rows: Record<string, string | number>[]
}>()
</script>

<template>
  <div class="table-wrap">
    <table class="table">
      <caption class="visually-hidden">{{ caption }}</caption>
      <thead>
        <tr>
          <th v-for="column in columns" :key="column.key" scope="col">{{ column.label }}</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="(row, index) in rows" :key="index">
          <td v-for="column in columns" :key="column.key">{{ row[column.key] }}</td>
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.table-wrap { overflow-x: auto; border: 1px solid var(--border); border-radius: var(--radius-md); }
.table { width: 100%; border-collapse: collapse; }
th, td { text-align: left; padding: var(--space-3) var(--space-4); border-bottom: 1px solid var(--border); }
th { color: var(--text-muted); font-size: 0.85rem; }
tbody tr:last-child td { border-bottom: 0; }
</style>
