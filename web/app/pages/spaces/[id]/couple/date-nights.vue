<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('couple.dateNights.title') })
</script>

<template>
  <CoupleShell v-slot="{ spaceId, archived }" :heading="t('couple.dateNights.title')">
    <CoupleDateNights :space-id="spaceId" :archived="archived" />
  </CoupleShell>
</template>
