<script setup lang="ts">
const { t } = useI18n()
</script>

<template>
  <p class="legal-links">
    <NuxtLink to="/privacy" data-testid="link-privacy">{{ t('legal.privacyLink') }}</NuxtLink>
    <NuxtLink to="/terms" data-testid="link-terms">{{ t('legal.termsLink') }}</NuxtLink>
  </p>
</template>

<style scoped>
.legal-links { display: flex; flex-wrap: wrap; gap: 0 var(--space-4); margin: var(--space-3) 0 0; }
.legal-links a { display: inline-flex; align-items: center; min-height: 44px; }
</style>
