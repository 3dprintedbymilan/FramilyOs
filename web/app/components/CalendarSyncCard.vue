<script setup lang="ts">
import type { CalendarConnection, CalendarConnectionSettings, CalendarConnectionsResponse, CalendarProvider } from '~/utils/calendarSync'

type Toggle = 'syncEvents' | 'syncDates' | 'showBusy'

const { t, localeProperties } = useI18n()
const syncApi = useCalendarSyncApi()
const route = useRoute()
const router = useRouter()

const data = ref<CalendarConnectionsResponse>({ providers: [], connections: [] })
const loading = ref(true)
const failed = ref(false)
const busyKey = ref('')
const notice = ref('')
const actionError = ref('')
const removeTarget = ref<CalendarConnection | null>(null)
const removeOpen = ref(false)
const adding = ref<'icloud' | 'ics' | null>(null)
const choosingId = ref('')
const choosingSetup = ref(false)

const locale = computed(() => localeProperties.value.language ?? 'en')
const connectable = computed(() => connectableProviders(data.value))
const hasAny = computed(() => data.value.connections.length > 0 || connectable.value.length > 0)
const reauthCount = computed(() => data.value.connections.filter(needsReauth).length)

const toggles: { key: Toggle, label: string, hint: string, writes: boolean }[] = [
  { key: 'syncEvents', label: 'calendar.sync.events', hint: 'calendar.sync.eventsHint', writes: true },
  { key: 'syncDates', label: 'calendar.sync.dates', hint: 'calendar.sync.datesHint', writes: true },
  { key: 'showBusy', label: 'calendar.sync.busy', hint: 'calendar.sync.busyHint', writes: false },
]

function visibleToggles(connection: CalendarConnection) {
  return toggles.filter((item) => !item.writes || canWriteTo(connection.provider))
}

function providerName(provider: CalendarProvider) {
  return t(`calendar.sync.providers.${provider}`)
}

function lastSynced(connection: CalendarConnection) {
  if (!connection.lastSyncAt) return t('calendar.sync.neverSynced')
  const date = new Date(connection.lastSyncAt)
  if (Number.isNaN(date.getTime())) return t('calendar.sync.neverSynced')
  return t('calendar.sync.lastSynced', { when: new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }).format(date) })
}

function targetSummary(connection: CalendarConnection) {
  return connection.targetCalendarId
    ? t('calendar.sync.summary.target', { calendar: connection.targetCalendarName || t('calendar.sync.summary.existing') })
    : t('calendar.sync.summary.dedicated')
}

function importSummary(connection: CalendarConnection) {
  const count = connection.importCalendarIds?.length ?? 0
  return t('calendar.sync.summary.import', { n: count }, count)
}

function reset() {
  notice.value = ''
  actionError.value = ''
}

async function load(quiet = false) {
  if (!quiet) loading.value = true
  failed.value = false
  try {
    data.value = await syncApi.list()
  }
  catch {
    failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function connect(provider: CalendarProvider) {
  if (busyKey.value) return
  reset()
  if (provider === 'icloud' || provider === 'ics') {
    choosingId.value = ''
    adding.value = provider
    return
  }
  busyKey.value = `connect:${provider}`
  try {
    const { authorizeUrl } = await syncApi.start(provider)
    await navigateTo(authorizeUrl, { external: true })
  }
  catch (caught) {
    actionError.value = toApiError(caught).code === 'provider_unavailable' ? t('calendar.sync.unavailable') : t('calendar.sync.actionFailed')
    void load(true)
  }
  finally {
    busyKey.value = ''
  }
}

function added(connection: CalendarConnection) {
  adding.value = null
  data.value = { ...data.value, connections: [...data.value.connections.filter((entry) => entry.id !== connection.id), connection] }
  notice.value = t('calendar.sync.connectedNotice')
  if (canWriteTo(connection.provider)) openChooser(connection, true)
}

function openChooser(connection: CalendarConnection, setup = false) {
  if (!setup) reset()
  adding.value = null
  choosingSetup.value = setup
  choosingId.value = connection.id
  void nextTick(() => document.querySelector<HTMLElement>('[data-testid="sync-chooser"]')?.scrollIntoView({ block: 'nearest' }))
}

function closeChooser() {
  choosingId.value = ''
  choosingSetup.value = false
}

function chooserSaved(connection: CalendarConnection, moved: boolean) {
  const target = data.value.connections.find((entry) => entry.id === connection.id)
  if (target) Object.assign(target, connection)
  closeChooser()
  notice.value = moved ? t('calendar.sync.chooser.savedMoved') : t('calendar.sync.saved')
}

async function toggle(connection: CalendarConnection, key: Toggle, value: boolean) {
  if (busyKey.value) return
  reset()
  busyKey.value = `toggle:${connection.id}`
  const previous = connection[key]
  connection[key] = value
  try {
    const updated = await syncApi.update(connection.id, pickSettings(connection))
    Object.assign(connection, updated)
    notice.value = t('calendar.sync.saved')
  }
  catch {
    connection[key] = previous
    actionError.value = t('calendar.sync.actionFailed')
  }
  finally {
    busyKey.value = ''
  }
}

async function syncNow(connection: CalendarConnection) {
  if (busyKey.value) return
  reset()
  busyKey.value = `sync:${connection.id}`
  try {
    await syncApi.syncNow(connection.id)
    notice.value = t('calendar.sync.syncQueued')
  }
  catch (caught) {
    actionError.value = toApiError(caught).status === 429 ? t('calendar.sync.rateLimited') : t('calendar.sync.actionFailed')
  }
  finally {
    busyKey.value = ''
  }
}

function askRemove(connection: CalendarConnection) {
  removeTarget.value = connection
  removeOpen.value = true
}

async function remove() {
  const target = removeTarget.value
  if (!target || busyKey.value) return
  reset()
  busyKey.value = `remove:${target.id}`
  try {
    await syncApi.remove(target.id)
    data.value = { ...data.value, connections: data.value.connections.filter((connection) => connection.id !== target.id) }
    if (choosingId.value === target.id) closeChooser()
    removeOpen.value = false
    notice.value = t('calendar.sync.disconnected', { provider: providerName(target.provider) })
  }
  catch {
    removeOpen.value = false
    actionError.value = t('calendar.sync.actionFailed')
  }
  finally {
    busyKey.value = ''
  }
}

function handleReturn() {
  const outcome = parseCalendarReturn(route.query.calendar)
  if (!outcome) return null
  if (outcome === 'connected') notice.value = t('calendar.sync.connectedNotice')
  else actionError.value = t('calendar.sync.connectError')
  const { calendar: _removed, ...rest } = route.query
  void router.replace({ query: rest })
  return outcome
}

onMounted(async () => {
  const outcome = handleReturn()
  await load()
  if (outcome === 'connected') {
    const fresh = connectionToSetUp(data.value.connections)
    if (fresh) openChooser(fresh, true)
  }
})
</script>

<template>
  <BaseCard data-testid="calendar-sync">
    <h2>{{ t('calendar.sync.title') }}</h2>
    <p class="muted">{{ t('calendar.sync.hint') }}</p>

    <LoadingState v-if="loading" />
    <ErrorState v-else-if="failed" :message="t('calendar.sync.loadFailed')" @retry="load()" />
    <template v-else>
      <p v-if="reauthCount" class="banner" role="alert" data-testid="sync-reauth">{{ t('calendar.sync.reauthBanner') }}</p>

      <p v-if="!hasAny" class="muted" data-testid="sync-none">{{ t('calendar.sync.none') }}</p>

      <ul v-if="data.connections.length" class="list">
        <li v-for="connection in data.connections" :key="connection.id" class="conn" :data-testid="`sync-${connection.provider}`">
          <div class="conn__head">
            <h3>{{ providerName(connection.provider) }}</h3>
            <StatusBadge :tone="connection.status === 'active' ? 'success' : connection.status === 'needs_reauth' ? 'warning' : 'danger'">
              {{ t(`calendar.sync.status.${connection.status}`) }}
            </StatusBadge>
          </div>
          <p class="account" data-testid="sync-account">{{ connection.accountEmail }}</p>
          <p class="muted small" data-testid="sync-last">{{ lastSynced(connection) }}</p>
          <p v-if="connection.status === 'error'" class="error small" data-testid="sync-last-error">{{ t('calendar.sync.syncError') }}</p>
          <p v-if="connection.status === 'needs_reauth'" class="error small" data-testid="sync-reauth-reason">{{ t(`calendar.sync.reauthReason.${connection.provider}`) }}</p>

          <div v-if="connection.status === 'needs_reauth' && connection.provider !== 'ics'" class="actions">
            <BaseButton v-if="connection.provider === 'icloud'" data-testid="sync-reconnect" @click="connect('icloud')">
              {{ t('calendar.sync.updatePassword') }}
            </BaseButton>
            <BaseButton v-else :loading="busyKey === `connect:${connection.provider}`" data-testid="sync-reconnect" @click="connect(connection.provider)">
              {{ t('calendar.sync.reconnect', { provider: providerName(connection.provider) }) }}
            </BaseButton>
          </div>

          <div v-if="canWriteTo(connection.provider)" class="summary" data-testid="sync-summary">
            <p class="small" data-testid="sync-target">{{ targetSummary(connection) }}</p>
            <p class="small muted" data-testid="sync-import">{{ importSummary(connection) }}</p>
          </div>
          <p v-else class="small muted" data-testid="sync-import">{{ t('calendar.sync.summary.ics') }}</p>

          <div class="toggles">
            <label v-for="item in visibleToggles(connection)" :key="item.key" class="switch">
              <input
                type="checkbox"
                role="switch"
                class="switch__input"
                :checked="connection[item.key]"
                :disabled="!!busyKey"
                :data-testid="`sync-toggle-${item.key}`"
                :aria-describedby="`${connection.id}-${item.key}-hint`"
                @change="toggle(connection, item.key, ($event.target as HTMLInputElement).checked)"
              >
              <span class="switch__text">
                <span class="switch__label">{{ t(item.label) }}</span>
                <span :id="`${connection.id}-${item.key}-hint`" class="muted small">{{ t(item.hint) }}</span>
              </span>
            </label>
          </div>

          <CalendarSyncChooser
            v-if="choosingId === connection.id"
            :connection="connection"
            :setup="choosingSetup"
            @saved="chooserSaved"
            @close="closeChooser"
          />

          <div class="actions">
            <BaseButton
              v-if="canWriteTo(connection.provider) && choosingId !== connection.id"
              variant="secondary"
              data-testid="sync-choose"
              :aria-label="t('calendar.sync.chooseLabel', { provider: providerName(connection.provider) })"
              @click="openChooser(connection)"
            >
              {{ t('calendar.sync.choose') }}
            </BaseButton>
            <BaseButton variant="secondary" :loading="busyKey === `sync:${connection.id}`" data-testid="sync-now" @click="syncNow(connection)">{{ t('calendar.sync.syncNow') }}</BaseButton>
            <BaseButton variant="secondary" data-testid="sync-disconnect" @click="askRemove(connection)">{{ t('calendar.sync.disconnect') }}</BaseButton>
          </div>
        </li>
      </ul>

      <CalendarSyncAddForm v-if="adding" :key="adding" :provider="adding" @added="added" @close="adding = null" />

      <section v-if="connectable.length" class="add" data-testid="sync-add">
        <h3 class="add__title">{{ t('calendar.sync.add') }}</h3>
        <div class="actions connect">
          <BaseButton v-for="provider in connectable" :key="provider" variant="secondary" :loading="busyKey === `connect:${provider}`" :data-testid="`sync-connect-${provider}`" @click="connect(provider)">
            {{ t(`calendar.sync.connect.${provider}`) }}
          </BaseButton>
        </div>
      </section>

      <p class="status" role="status" aria-live="polite" data-testid="sync-notice">{{ notice }}</p>
      <p v-if="actionError" class="error" role="alert" data-testid="sync-error">{{ actionError }}</p>
    </template>

    <BaseDialog v-model="removeOpen" :title="t('calendar.sync.disconnectTitle', { provider: removeTarget ? providerName(removeTarget.provider) : '' })">
      <p>{{ removeTarget?.provider === 'ics' ? t('calendar.sync.disconnectHintIcs') : t('calendar.sync.disconnectHint') }}</p>
      <template #actions>
        <BaseButton variant="secondary" data-testid="sync-disconnect-cancel" @click="removeOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="!!removeTarget && busyKey === `remove:${removeTarget.id}`" data-testid="sync-disconnect-confirm" @click="remove">{{ t('calendar.sync.disconnect') }}</BaseButton>
      </template>
    </BaseDialog>
  </BaseCard>
</template>

<style scoped>
.muted { margin: 0 0 var(--space-3); color: var(--text-muted); }
.small { font-size: 0.9rem; margin: 0; }
.list { list-style: none; margin: 0 0 var(--space-4); padding: 0; display: grid; gap: var(--space-4); }
.conn { display: grid; gap: var(--space-2); padding: var(--space-4); border: 1px solid var(--border); border-radius: var(--radius-md); background: var(--surface-2); }
.conn__head { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; }
.conn__head h3 { margin: 0; }
.account { margin: 0; font-weight: 600; overflow-wrap: anywhere; }
.summary { display: grid; gap: 2px; }
.banner { margin: 0 0 var(--space-3); padding: var(--space-3) var(--space-4); border-radius: var(--radius-md); border: 1px solid var(--warning, currentcolor); }
.toggles { display: grid; gap: var(--space-1); margin: var(--space-2) 0; }
.switch { display: flex; align-items: flex-start; gap: var(--space-3); min-height: 44px; padding: var(--space-2) 0; cursor: pointer; }
.switch__input { width: 24px; height: 24px; accent-color: var(--accent); flex: none; margin-top: 2px; }
.switch__text { display: grid; gap: 2px; }
.switch__label { font-weight: 600; }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-3); align-items: center; }
.add { display: grid; gap: var(--space-2); }
.add__title { margin: 0; font-size: 1rem; }
.connect { margin-top: var(--space-1); }
.status { margin: var(--space-2) 0 0; min-height: 1.2em; color: var(--text-muted); }
.error { margin: var(--space-2) 0 0; color: var(--danger); }
</style>
