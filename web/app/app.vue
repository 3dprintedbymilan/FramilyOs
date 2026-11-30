<script setup lang="ts">
useTheme()
const { t } = useI18n()
useHead({ titleTemplate: (title) => (title ? `${title} - ${t('app.name')}` : t('app.name')) })
</script>

<template>
  <NuxtPwaAssets />
  <NuxtLayout>
    <NuxtPage />
  </NuxtLayout>
</template>
