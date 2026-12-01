<script setup lang="ts">
import type { NotificationView } from '~/utils/notifications'

const props = withDefaults(defineProps<{ limit?: number, seeAll?: boolean }>(), { limit: undefined, seeAll: false })

const { t, locale } = useI18n()
const notificationsApi = useNotificationsApi()
const { count, refreshCount, adjustCount, setCount } = useNotifications()
const list = usePagedList<NotificationView>((cursor) => notificationsApi.list(cursor, props.limit), (item) => item.id)
const actionFailed = ref(false)
const linkComponent = resolveComponent('NuxtLink')

const hasUnread = computed(() => list.items.value.some((item) => !item.readAt) || count.value > 0)

onMounted(async () => {
  await list.load()
  void refreshCount()
})

function sentence(item: NotificationView) {
  const merged = item.spaceName && !item.payload?.spaceName ? { spaceName: item.spaceName, ...item.payload } : item.payload
  const described = describeNotification(item.type, merged, locale.value)
  return t(described.key, described.params)
}

async function open(item: NotificationView) {
  if (item.readAt) return
  actionFailed.value = false
  const readAt = new Date().toISOString()
  list.replace({ ...item, readAt })
  adjustCount(-1)
  try {
    await notificationsApi.markRead(item.id)
    void refreshCount()
  }
  catch {
    list.replace(item)
    adjustCount(1)
    actionFailed.value = true
  }
}

async function readAll() {
  actionFailed.value = false
  const snapshot = list.items.value
  const previousCount = count.value
  const readAt = new Date().toISOString()
  list.items.value = markAllRead(snapshot, readAt)
  setCount(0)
  try {
    await notificationsApi.markAllRead()
    void refreshCount()
  }
  catch {
    list.items.value = snapshot
    setCount(previousCount)
    actionFailed.value = true
  }
}

async function dismiss(item: NotificationView) {
  actionFailed.value = false
  const index = list.items.value.findIndex((existing) => existing.id === item.id)
  list.remove(item.id)
  if (!item.readAt) adjustCount(-1)
  try {
    await notificationsApi.dismiss(item.id)
    void refreshCount()
  }
  catch {
    const restored = [...list.items.value]
    restored.splice(Math.max(0, index), 0, item)
    list.items.value = restored
    if (!item.readAt) adjustCount(1)
    actionFailed.value = true
  }
}
</script>

<template>
  <div class="notifications">
    <LoadingState v-if="list.loading.value" />
    <BaseCard v-else-if="list.failed.value"><ErrorState @retry="list.load" /></BaseCard>
    <BaseCard v-else-if="!list.items.value.length">
      <EmptyState :title="t('notifications.emptyTitle')" :hint="t('notifications.emptyHint')" />
    </BaseCard>
    <template v-else>
      <div class="notifications__bar">
        <BaseButton variant="secondary" :disabled="!hasUnread" data-testid="mark-all-read" @click="readAll">
          {{ t('notifications.markAllRead') }}
        </BaseButton>
      </div>
      <p v-if="actionFailed" class="notifications__error" role="alert">{{ t('notifications.actionFailed') }}</p>
      <ul class="notifications__list">
        <li
          v-for="item in list.items.value"
          :key="item.id"
          class="notification"
          :class="{ 'notification--unread': !item.readAt }"
          data-testid="notification-item"
          :data-type="item.type"
          :data-unread="item.readAt ? 'false' : 'true'"
        >
          <component
            :is="notificationTarget(item) ? linkComponent : 'button'"
            v-bind="notificationTarget(item) ? { to: notificationTarget(item) } : { type: 'button' }"
            class="notification__main"
            @click="open(item)"
          >
            <span class="notification__icon"><NavIcon :path="notificationIconPaths[notificationIcon(item.type)]" /></span>
            <span class="notification__body">
              <span class="notification__text">
                <span v-if="!item.readAt" class="visually-hidden">{{ t('notifications.unread') }}: </span>{{ sentence(item) }}
              </span>
              <span class="notification__meta">
                <span v-if="item.spaceName">{{ item.spaceName }} · </span><time :datetime="item.createdAt">{{ relativeTime(item.createdAt, new Date(), locale) }}</time>
              </span>
            </span>
            <span v-if="!item.readAt" class="notification__dot" aria-hidden="true" />
          </component>
          <button type="button" class="notification__dismiss" data-testid="dismiss-notification" :aria-label="t('notifications.dismiss')" @click="dismiss(item)">
            <NavIcon path="M6 6l12 12M18 6L6 18" />
          </button>
        </li>
      </ul>
      <div v-if="!props.seeAll && list.hasMore.value" class="notifications__more">
        <BaseButton variant="secondary" :loading="list.loadingMore.value" data-testid="load-more" @click="list.loadMore">
          {{ list.loadingMore.value ? t("notifications.loadingMore") : t("notifications.loadMore") }}
        </BaseButton>
        <p v-if="list.moreFailed.value" class="notifications__error" role="alert">{{ t("notifications.loadMoreFailed") }}</p>
      </div>
      <NuxtLink v-if="props.seeAll" to="/notifications" class="notifications__all tap-link" data-testid="see-all-notifications">
        {{ t('notifications.seeAll') }}
      </NuxtLink>
    </template>
  </div>
</template>

<style scoped>
.notifications { display: grid; gap: var(--space-3); max-width: 720px; }
.notifications__bar { display: flex; justify-content: flex-end; }
.notifications__list { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-2); }
.notification {
  display: flex;
  align-items: stretch;
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  overflow: hidden;
}
.notification--unread { background: var(--surface-2); border-left: 4px solid var(--accent); }
.notification--unread .notification__text { font-weight: 700; }
.notification__main {
  display: flex;
  flex: 1;
  min-width: 0;
  align-items: flex-start;
  gap: var(--space-3);
  min-height: 44px;
  padding: var(--space-3) var(--space-3) var(--space-3) var(--space-4);
  background: none;
  border: 0;
  color: var(--text);
  font: inherit;
  text-align: left;
  text-decoration: none;
  cursor: pointer;
}
.notification__icon {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: none;
  width: 36px;
  height: 36px;
  border-radius: 50%;
  background: var(--surface);
  color: var(--accent);
  border: 1px solid var(--border);
}
.notification__body { display: grid; gap: 2px; min-width: 0; flex: 1; }
.notification__text { overflow-wrap: anywhere; }
.notification__meta { color: var(--text-muted); font-size: 0.85rem; overflow-wrap: anywhere; }
.notification__dot { flex: none; width: 10px; height: 10px; margin-top: 8px; border-radius: 50%; background: var(--accent); }
.notification__dismiss {
  flex: none;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 44px;
  min-height: 44px;
  background: none;
  border: 0;
  color: var(--text-muted);
  cursor: pointer;
}
.notifications__more { display: grid; justify-items: center; gap: var(--space-2); }
.notifications__all { justify-self: center; font-weight: 600; }
.notifications__error { margin: 0; color: var(--danger); }
</style>
