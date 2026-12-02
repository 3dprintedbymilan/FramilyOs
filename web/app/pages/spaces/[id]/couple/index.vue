<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('couple.overview.title') })
</script>

<template>
  <CoupleShell v-slot="{ spaceId, archived }" :heading="t('couple.overview.title')">
    <CoupleOverview :space-id="spaceId" :archived="archived" />
  </CoupleShell>
</template>
