<script setup lang="ts">
const { t } = useI18n()
useHead({ title: t('couple.notes.title') })
</script>

<template>
  <CoupleShell v-slot="{ spaceId, archived }" :heading="t('couple.notes.title')">
    <CoupleNotes :space-id="spaceId" :archived="archived" />
  </CoupleShell>
</template>
