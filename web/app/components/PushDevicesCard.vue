<script setup lang="ts">
import type { PushDevice, PushState } from '~/utils/push'
import { derivePushState, deviceLabel, pushSupported, urlBase64ToUint8Array } from '~/utils/push'

const props = defineProps<{ available: boolean }>()

const { t, localeProperties } = useI18n()
const pushApi = usePushApi()

const deviceKey = 'framily_push_device'
const state = ref<PushState>('loading')
const devices = ref<PushDevice[]>([])
const devicesFailed = ref(false)
const thisDeviceId = ref('')
const busyKey = ref('')
const notice = ref('')
const actionError = ref('')

const locale = computed(() => localeProperties.value.language ?? 'en')
const showCard = computed(() => props.available)

function readStoredId(): string {
  try {
    return localStorage.getItem(deviceKey) ?? ''
  }
  catch {
    return ''
  }
}

function storeId(id: string) {
  thisDeviceId.value = id
  try {
    if (id) localStorage.setItem(deviceKey, id)
    else localStorage.removeItem(deviceKey)
  }
  catch {
    // storage unavailable: the device just is not marked as this one
  }
}

async function currentSubscription(): Promise<PushSubscription | null> {
  try {
    const registration = await navigator.serviceWorker.ready
    return await registration.pushManager.getSubscription()
  }
  catch {
    return null
  }
}

async function detect() {
  const supported = pushSupported({
    hasServiceWorker: typeof navigator !== 'undefined' && 'serviceWorker' in navigator,
    hasPushManager: typeof window !== 'undefined' && 'PushManager' in window,
    hasNotification: typeof window !== 'undefined' && 'Notification' in window,
  })
  if (!supported || !props.available) {
    state.value = derivePushState({ supported, available: props.available, permission: 'default', subscribed: false })
    return
  }
  const subscribed = !!(await currentSubscription())
  state.value = derivePushState({ supported, available: true, permission: Notification.permission, subscribed })
}

async function loadDevices() {
  devicesFailed.value = false
  try {
    devices.value = await pushApi.list()
  }
  catch {
    devicesFailed.value = true
  }
}

async function load() {
  state.value = 'loading' as PushState
  thisDeviceId.value = readStoredId()
  await detect()
  const current = state.value as PushState
  if (current !== 'unsupported' && current !== 'unavailable') await loadDevices()
}

function reset() {
  notice.value = ''
  actionError.value = ''
}

async function enable() {
  if (busyKey.value) return
  reset()
  busyKey.value = 'enable'
  try {
    const permission = await Notification.requestPermission()
    if (permission !== 'granted') {
      state.value = permission === 'denied' ? 'denied' : 'default'
      return
    }
    const publicKey = await pushApi.publicKey()
    const registration = await navigator.serviceWorker.ready
    const subscription = (await registration.pushManager.getSubscription())
      ?? await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: urlBase64ToUint8Array(publicKey) })
    const json = subscription.toJSON() as { endpoint?: string, keys?: { p256dh?: string, auth?: string } }
    if (!json.endpoint || !json.keys?.p256dh || !json.keys.auth) throw new Error('incomplete subscription')
    const created = await pushApi.register(
      { endpoint: json.endpoint, keys: { p256dh: json.keys.p256dh, auth: json.keys.auth } },
      deviceLabel(navigator.userAgent),
    )
    if (created?.id) storeId(created.id)
    state.value = 'enabled'
    notice.value = t('notificationSettings.push.enabledNotice')
    await loadDevices()
  }
  catch {
    actionError.value = t('notificationSettings.push.enableFailed')
    await detect()
  }
  finally {
    busyKey.value = ''
  }
}

async function sendTest(device: PushDevice) {
  if (busyKey.value) return
  reset()
  busyKey.value = `test:${device.id}`
  try {
    await pushApi.test(device.id)
    notice.value = t('notificationSettings.push.testSent')
  }
  catch (caught) {
    actionError.value = toApiError(caught).status === 429 ? t('notificationSettings.push.testRateLimited') : t('notificationSettings.push.actionFailed')
  }
  finally {
    busyKey.value = ''
  }
}

async function remove(device: PushDevice) {
  if (busyKey.value) return
  reset()
  busyKey.value = `remove:${device.id}`
  try {
    await pushApi.remove(device.id)
    devices.value = devices.value.filter((entry) => entry.id !== device.id)
    if (device.id === thisDeviceId.value) {
      const subscription = await currentSubscription()
      await subscription?.unsubscribe().catch(() => false)
      storeId('')
      await detect()
    }
    notice.value = t('notificationSettings.push.removedNotice')
  }
  catch {
    actionError.value = t('notificationSettings.push.actionFailed')
  }
  finally {
    busyKey.value = ''
  }
}

function lastUsed(device: PushDevice) {
  if (!device.lastSuccessAt) return t('notificationSettings.push.neverUsed')
  const date = new Date(device.lastSuccessAt)
  if (Number.isNaN(date.getTime())) return t('notificationSettings.push.neverUsed')
  return t('notificationSettings.push.lastUsed', { when: new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }).format(date) })
}

function nameOf(device: PushDevice) {
  return device.label || t('notificationSettings.push.unnamedDevice')
}

onMounted(() => {
  void load()
})

watch(() => props.available, () => {
  if (state.value !== 'loading') void load()
})
</script>

<template>
  <BaseCard v-if="showCard" data-testid="push-card">
    <h2>{{ t('notificationSettings.push.title') }}</h2>
    <p class="muted">{{ t('notificationSettings.push.hint') }}</p>

    <LoadingState v-if="state === 'loading'" />

    <template v-else>
      <p v-if="state === 'unsupported'" class="note" data-testid="push-unsupported">{{ t('notificationSettings.push.unsupported') }}</p>

      <p v-else-if="state === 'denied'" class="note" data-testid="push-denied">{{ t('notificationSettings.push.denied') }}</p>

      <div v-else-if="state === 'default'" class="actions">
        <BaseButton :loading="busyKey === 'enable'" data-testid="push-enable" @click="enable">{{ t('notificationSettings.push.enable') }}</BaseButton>
      </div>

      <p v-else-if="state === 'enabled'" class="note" data-testid="push-enabled">{{ t('notificationSettings.push.enabled') }}</p>

      <template v-if="state !== 'unsupported'">
        <p v-if="devicesFailed" class="error" role="alert" data-testid="push-devices-failed">
          {{ t('notificationSettings.push.loadFailed') }}
          <BaseButton variant="ghost" data-testid="push-devices-retry" @click="loadDevices">{{ t('states.retry') }}</BaseButton>
        </p>
        <template v-else>
          <h3 class="devices__title">{{ t('notificationSettings.push.devices') }}</h3>
          <p v-if="!devices.length" class="muted" data-testid="push-none">{{ t('notificationSettings.push.none') }}</p>
          <ul v-else class="devices">
            <li v-for="device in devices" :key="device.id" class="device" data-testid="push-device">
              <div class="device__info">
                <p class="device__name">
                  {{ nameOf(device) }}
                  <StatusBadge v-if="device.id === thisDeviceId" tone="success">{{ t('notificationSettings.push.thisDevice') }}</StatusBadge>
                </p>
                <p class="muted small">{{ lastUsed(device) }}</p>
              </div>
              <div class="actions">
                <BaseButton
                  variant="secondary"
                  :loading="busyKey === `test:${device.id}`"
                  :aria-label="t('notificationSettings.push.testLabel', { device: nameOf(device) })"
                  data-testid="push-test"
                  @click="sendTest(device)"
                >
                  {{ t('notificationSettings.push.test') }}
                </BaseButton>
                <BaseButton
                  variant="secondary"
                  :loading="busyKey === `remove:${device.id}`"
                  :aria-label="t('notificationSettings.push.removeLabel', { device: nameOf(device) })"
                  data-testid="push-remove"
                  @click="remove(device)"
                >
                  {{ t('notificationSettings.push.remove') }}
                </BaseButton>
              </div>
            </li>
          </ul>
        </template>
      </template>

      <p class="status" role="status" aria-live="polite" data-testid="push-notice">{{ notice }}</p>
      <p v-if="actionError" class="error" role="alert" data-testid="push-error">{{ actionError }}</p>
    </template>
  </BaseCard>
</template>

<style scoped>
.muted { margin: 0 0 var(--space-3); color: var(--text-muted); }
.small { font-size: 0.9rem; margin: 0; }
.note { margin: 0 0 var(--space-3); padding: var(--space-3) var(--space-4); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); align-items: center; }
.devices__title { margin: var(--space-4) 0 var(--space-2); font-size: 1rem; }
.devices { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-3); }
.device { display: grid; gap: var(--space-2); padding: var(--space-4); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface-2); }
.device__name { margin: 0; font-weight: 600; display: flex; flex-wrap: wrap; gap: var(--space-2); align-items: center; overflow-wrap: anywhere; }
.status { margin: var(--space-2) 0 0; min-height: 1.2em; color: var(--text-muted); }
.error { margin: var(--space-2) 0 0; color: var(--danger); }
</style>
