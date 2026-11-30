<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('nav.home') })
</script>

<template>
  <div>
    <h1>{{ t('home.title') }}</h1>
    <p class="lead">{{ t('home.subtitle') }}</p>
    <BaseCard>
      <EmptyState :title="t('home.emptyTitle')" :hint="t('home.emptyHint')" />
    </BaseCard>
  </div>
</template>

<style scoped>
.lead { color: var(--text-muted); margin-bottom: var(--space-5); }
</style>
