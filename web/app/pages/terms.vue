<script setup lang="ts">
definePageMeta({ layout: 'auth' })
</script>

<template>
  <LegalDocument kind="terms" :sections="termsSections" />
</template>
