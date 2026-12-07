<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('couple.settings.title') })
</script>

<template>
  <CoupleShell v-slot="{ spaceId, archived }" :heading="t('couple.settings.title')">
    <CoupleSettings :space-id="spaceId" :archived="archived" />
  </CoupleShell>
</template>
