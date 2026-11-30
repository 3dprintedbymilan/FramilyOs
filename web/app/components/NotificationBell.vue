<script setup lang="ts">
import { notificationIconPaths } from '~/utils/notifications'

const { t } = useI18n()
const { count } = useNotifications()
const badge = computed(() => formatBadge(count.value))
const label = computed(() => (badge.value ? t('notifications.bellLabel', { count: badge.value }) : t('notifications.title')))
</script>

<template>
  <NuxtLink to="/notifications" class="bell" data-testid="notification-bell" :aria-label="label">
    <NavIcon :path="notificationIconPaths.bell" />
    <span v-if="badge" class="bell__badge" data-testid="notification-badge" aria-hidden="true">{{ badge }}</span>
  </NuxtLink>
</template>

<style scoped>
.bell {
  position: relative;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: none;
  width: 44px;
  height: 44px;
  border-radius: 50%;
  color: var(--text);
  text-decoration: none;
}
.bell[aria-current='page'] { color: var(--accent); background: var(--surface-2); }
.bell__badge {
  position: absolute;
  top: 2px;
  right: 0;
  min-width: 20px;
  height: 20px;
  padding: 0 5px;
  border-radius: 999px;
  background: var(--danger);
  color: var(--accent-contrast);
  border: 2px solid var(--surface);
  font-size: 0.7rem;
  font-weight: 800;
  line-height: 16px;
  text-align: center;
  box-sizing: border-box;
}
</style>
