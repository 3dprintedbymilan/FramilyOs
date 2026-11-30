<script setup lang="ts">
import { sectionByKey } from '~/utils/navigation'

const route = useRoute()
const { t } = useI18n()
const key = String(route.params.section)
const section = sectionByKey(key)
if (!section) {
  throw createError({ statusCode: 404, statusMessage: 'Not found', fatal: true })
}
useHead({ title: t(`nav.${key}`) })
</script>

<template>
  <div>
    <h1>{{ t(`nav.${key}`) }}</h1>
    <BaseCard>
      <EmptyState :title="t('states.comingSoonTitle')" :hint="t('states.comingSoonHint')" />
    </BaseCard>
  </div>
</template>
