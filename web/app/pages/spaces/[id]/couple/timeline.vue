<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('couple.timeline.title') })
</script>

<template>
  <CoupleShell v-slot="{ spaceId, archived }" :heading="t('couple.timeline.title')">
    <CoupleTimeline :space-id="spaceId" :archived="archived" />
  </CoupleShell>
</template>
