<script setup lang="ts">
definePageMeta({ layout: 'auth' })
</script>

<template>
  <LegalDocument kind="privacy" :sections="privacySections" />
</template>
