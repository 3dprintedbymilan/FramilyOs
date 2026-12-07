<script setup lang="ts">
const props = defineProps<{ spaceId: string, current: 'trips' | 'restaurants' | 'festivals' }>()
const { t } = useI18n()
const tabs = computed(() => (['trips', 'restaurants', 'festivals'] as const).map((key) => ({ key, to: `/spaces/${props.spaceId}/${key}` })))
</script>

<template>
  <nav class="tp-tabs" :aria-label="t('trips.nav.label')" data-testid="trips-nav">
    <NuxtLink
      v-for="tab in tabs"
      :key="tab.key"
      :to="tab.to"
      class="tp-tab"
      :aria-current="current === tab.key ? 'page' : undefined"
      :data-testid="`nav-${tab.key}`"
    >
      {{ t(`trips.nav.${tab.key}`) }}
    </NuxtLink>
  </nav>
</template>
