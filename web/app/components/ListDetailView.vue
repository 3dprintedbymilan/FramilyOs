<script setup lang="ts">
import type { ItemBody, ItemFormErrors, ListDetail, ListItem } from '~/utils/lists'
import {
  applyOrder, buildItemBody, emptyItemForm, hasErrors, isWishlist, listErrorKey, mapItemServerFields, mapListServerFields,
  maxItemsPerList, moveBefore, moveWithin, recount, reservationState, sortCompleted, splitItems, validateItemForm, validateListForm,
} from '~/utils/lists'
import type { SpaceMember, SpaceRole } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, listId: string, myRole: SpaceRole, embedded?: boolean }>()
const emit = defineEmits<{ deleted: [], changed: [list: ListDetail] }>()

const { t, localeProperties } = useI18n()
const { who } = useAuthorText()
const router = useRouter()
const listsApi = useListsApi(props.spaceId)
const locale = computed(() => localeProperties.value.language ?? 'en')
const currency = computed(() => list.value?.currency || 'EUR')

const list = ref<ListDetail | null>(null)
const loading = ref(true)
const failed = ref(false)
const notFound = ref(false)
const actionError = ref('')
const announcement = ref('')
const members = ref<SpaceMember[]>([])
const busyIds = ref<Set<string>>(new Set())
const editingId = ref<string | null>(null)
const draggingId = ref<string | null>(null)

const form = reactive(emptyItemForm())
const formErrors = ref<ItemFormErrors>({})
const formServerErrors = ref<ItemFormErrors>({})
const adding = ref(false)
const detailsOpen = ref(false)

const confirmingClear = ref(false)
const confirmingDelete = ref(false)
const editingList = ref(false)
const listForm = reactive({ title: '', description: '' })
const listErrors = ref<Partial<Record<'title' | 'description', string>>>({})
const listServerErrors = ref<Partial<Record<'title' | 'description', string>>>({})
const listBusy = ref(false)

const wishlist = computed(() => !!list.value && isWishlist(list.value.kind))
const archived = computed(() => !!list.value?.archivedAt)
const items = computed(() => list.value?.items ?? [])
const groups = computed(() => splitItems(items.value))
const completed = computed(() => (list.value?.kind === 'BucketList' ? sortCompleted(groups.value.done) : groups.value.done))
const allIds = computed(() => [...items.value].sort((a, b) => a.position - b.position).map((item) => item.id))
const openIds = computed(() => groups.value.open.map((item) => item.id))
const isAdmin = computed(() => props.myRole !== 'Member')
const full = computed(() => items.value.length >= maxItemsPerList)
const canClear = computed(() => !archived.value && !!list.value && ['Shopping', 'Packing'].includes(list.value.kind) && groups.value.done.length > 0)
const textMessage = computed(() => (formErrors.value.text ? t(formErrors.value.text) : formServerErrors.value.text ?? ''))

function say(text: string) {
  announcement.value = ''
  void nextTick(() => {
    announcement.value = text
  })
}

function fail(caught: unknown, fallback = 'lists.errors.generic') {
  const error = toApiError(caught)
  actionError.value = t(listErrorKey(error, fallback))
  if (error.code === 'list_archived') void silentReload()
}

async function load() {
  loading.value = true
  failed.value = false
  notFound.value = false
  try {
    list.value = await listsApi.get(props.listId)
  }
  catch (caught) {
    if (toApiError(caught).status === 404) notFound.value = true
    else failed.value = true
  }
  finally {
    loading.value = false
  }
}

async function silentReload() {
  try {
    list.value = await listsApi.get(props.listId)
  }
  catch { /* keep what is on screen */ }
}

onMounted(() => {
  void load()
  void listsApi.members().then((result) => {
    members.value = result
  }).catch(() => {})
})

function setItems(next: ListItem[]) {
  if (!list.value) return
  list.value = { ...recount(list.value, next), items: next }
  if (list.value) emit('changed', list.value)
}

function replaceItem(updated: ListItem) {
  setItems(items.value.map((item) => (item.id === updated.id ? updated : item)))
}

function withBusy<T>(id: string, work: () => Promise<T>): Promise<T> {
  busyIds.value = new Set(busyIds.value).add(id)
  return work().finally(() => {
    const next = new Set(busyIds.value)
    next.delete(id)
    busyIds.value = next
  })
}

/* ---------- permissions ---------- */

const canToggle = (_item: ListItem) => !archived.value && (!wishlist.value || !!list.value?.ownerOnlyView)
const stateOf = (item: ListItem) => reservationState(list.value!, item)
const toggleLabel = (item: ListItem) => {
  if (wishlist.value) return item.done ? t('lists.wishlist.markNotReceived') : t('lists.wishlist.markReceived')
  return item.done ? t('lists.item.markNotDone') : t('lists.item.markDone')
}

/* ---------- items ---------- */

async function toggle(item: ListItem) {
  if (busyIds.value.has(item.id)) return
  actionError.value = ''
  const before = items.value
  const done = !item.done
  replaceItem({ ...item, done, doneAt: done ? new Date().toISOString() : null })
  say(done ? t('lists.item.announceDone', { item: item.text }) : t('lists.item.announceUndone', { item: item.text }))
  try {
    await withBusy(item.id, async () => replaceItem(await listsApi.setDone(props.listId, item.id, done)))
  }
  catch (caught) {
    setItems(before)
    fail(caught, 'lists.errors.toggleFailed')
  }
}

async function addItem() {
  if (adding.value || !list.value) return
  actionError.value = ''
  formServerErrors.value = {}
  formErrors.value = validateItemForm(form, locale.value, currency.value, wishlist.value)
  if (hasErrors(formErrors.value)) {
    if (formErrors.value.text) document.getElementById('new-item-text')?.focus()
    return
  }
  adding.value = true
  try {
    const created = await listsApi.addItem(props.listId, buildItemBody(form, locale.value, currency.value, wishlist.value))
    setItems([...items.value, created])
    Object.assign(form, emptyItemForm())
    detailsOpen.value = false
    say(t('lists.item.announceAdded', { item: created.text }))
  }
  catch (caught) {
    const error = toApiError(caught)
    formServerErrors.value = mapItemServerFields(error.fields)
    if (!hasErrors(formServerErrors.value)) fail(caught, 'lists.errors.addFailed')
  }
  finally {
    adding.value = false
    void nextTick(() => document.getElementById('new-item-text')?.focus())
  }
}

async function saveItem(item: ListItem, body: ItemBody): Promise<ItemFormErrors | null> {
  actionError.value = ''
  try {
    replaceItem(await listsApi.updateItem(props.listId, item.id, body))
    editingId.value = null
    say(t('lists.item.announceSaved', { item: body.text }))
    void nextTick(() => document.querySelector<HTMLElement>(`[data-item-id="${item.id}"] [data-testid="edit-item"]`)?.focus())
    return null
  }
  catch (caught) {
    const error = toApiError(caught)
    const mapped = mapItemServerFields(error.fields)
    if (hasErrors(mapped)) return mapped
    fail(caught, 'lists.errors.saveFailed')
    return {}
  }
}

async function removeItem(item: ListItem) {
  actionError.value = ''
  try {
    await withBusy(item.id, () => listsApi.removeItem(props.listId, item.id))
    setItems(items.value.filter((existing) => existing.id !== item.id))
    say(t('lists.item.announceDeleted', { item: item.text }))
    void nextTick(() => document.getElementById('new-item-text')?.focus())
  }
  catch (caught) {
    fail(caught, 'lists.errors.deleteFailed')
  }
}

async function clearCompleted() {
  confirmingClear.value = false
  actionError.value = ''
  const targets = [...groups.value.done]
  let removed = 0
  for (const item of targets) {
    try {
      await listsApi.removeItem(props.listId, item.id)
      setItems(items.value.filter((existing) => existing.id !== item.id))
      removed += 1
    }
    catch (caught) {
      fail(caught, 'lists.errors.deleteFailed')
      break
    }
  }
  if (removed) say(t('lists.clearedAnnounce', removed))
}

/* ---------- reorder ---------- */

async function applyNewOrder(order: string[] | null, moved?: string) {
  if (!order || !list.value) return
  actionError.value = ''
  const before = items.value
  setItems(applyOrder(items.value, order))
  const position = moved ? order.indexOf(moved) + 1 : 0
  if (moved) say(t('lists.item.announceMoved', { item: before.find((item) => item.id === moved)?.text ?? '', position, total: order.length }))
  try {
    const result = await listsApi.reorder(props.listId, order)
    if (list.value && Array.isArray(result?.items)) list.value = { ...list.value, ...result, items: result.items }
  }
  catch (caught) {
    setItems(before)
    fail(caught, 'lists.errors.reorderFailed')
    if ([400, 409].includes(toApiError(caught).status)) await silentReload()
  }
  if (moved) void nextTick(() => document.querySelector<HTMLElement>(`[data-item-id="${moved}"] [data-testid="move-${(order.indexOf(moved) < before.findIndex((item) => item.id === moved)) ? 'up' : 'down'}"]`)?.focus())
}

const move = (item: ListItem, direction: -1 | 1) => applyNewOrder(moveWithin(allIds.value, openIds.value, item.id, direction), item.id)

function dropOn(target: ListItem) {
  const dragged = draggingId.value
  draggingId.value = null
  if (dragged) void applyNewOrder(moveBefore(allIds.value, dragged, target.id), dragged)
}

/* ---------- reservations ---------- */

async function reserve(item: ListItem, release: boolean) {
  actionError.value = ''
  try {
    const updated = await withBusy(item.id, () => (release ? listsApi.release(props.listId, item.id) : listsApi.reserve(props.listId, item.id)))
    replaceItem(updated)
    say(release ? t('lists.wishlist.announceReleased', { item: item.text }) : t('lists.wishlist.announceReserved', { item: item.text }))
  }
  catch (caught) {
    fail(caught, 'lists.errors.reserveFailed')
    await silentReload()
  }
}

/* ---------- list level ---------- */

function startEditList() {
  if (!list.value) return
  listForm.title = list.value.title
  listForm.description = list.value.description ?? ''
  listErrors.value = {}
  listServerErrors.value = {}
  editingList.value = true
  void nextTick(() => document.getElementById('edit-list-title')?.focus())
}

async function saveList() {
  if (!list.value || listBusy.value) return
  listServerErrors.value = {}
  const issues = validateListForm({ title: listForm.title, description: listForm.description, kind: list.value.kind, wishlistOwnerUserId: '' })
  listErrors.value = issues
  if (hasErrors(issues)) return
  listBusy.value = true
  try {
    const updated = await listsApi.update(props.listId, { title: listForm.title.trim(), description: listForm.description.trim() || null })
    list.value = { ...list.value, ...updated, items: items.value }
    editingList.value = false
    say(t('lists.announceListSaved'))
  }
  catch (caught) {
    const error = toApiError(caught)
    listServerErrors.value = mapListServerFields(error.fields)
    if (!hasErrors(listServerErrors.value)) fail(caught, 'lists.errors.saveFailed')
  }
  finally {
    listBusy.value = false
  }
}

async function setArchived(archive: boolean) {
  if (!list.value) return
  actionError.value = ''
  try {
    const updated = await (archive ? listsApi.archive(props.listId) : listsApi.unarchive(props.listId))
    list.value = { ...list.value, ...updated, items: items.value, archivedAt: updated.archivedAt ?? (archive ? new Date().toISOString() : null) }
    say(archive ? t('lists.announceArchived') : t('lists.announceUnarchived'))
  }
  catch (caught) {
    fail(caught, 'lists.errors.archiveFailed')
  }
}

async function deleteList() {
  actionError.value = ''
  try {
    await listsApi.remove(props.listId)
    if (props.embedded) emit('deleted')
    else await router.push(`/spaces/${props.spaceId}/lists`)
  }
  catch (caught) {
    confirmingDelete.value = false
    fail(caught, 'lists.errors.deleteListFailed')
  }
}
</script>

<template>
  <div class="detail">
    <NuxtLink v-if="!embedded" :to="`/spaces/${spaceId}/lists`" class="back tap-link">{{ t('lists.backToList') }}</NuxtLink>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="list-not-found">
      <EmptyState :title="t('lists.notFoundTitle')" :hint="t('lists.notFoundHint')" />
    </BaseCard>
    <BaseCard v-else-if="failed || !list"><ErrorState :message="t('lists.loadFailed')" @retry="load" /></BaseCard>

    <template v-else>
      <BaseCard>
        <header class="head">
          <div class="head__text">
            <h2 class="head__title" data-testid="list-title">{{ list.title }}</h2>
            <p v-if="list.wishlistOwner" class="head__owner" data-testid="wishlist-owner-name">{{ t('lists.wishlist.ownerOf', { name: who(list.wishlistOwner) }) }}</p>
            <p v-if="list.description" class="head__description">{{ list.description }}</p>
            <p class="head__badges">
              <StatusBadge>{{ t(`lists.kinds.${list.kind}`) }}</StatusBadge>
              <StatusBadge v-if="archived" tone="warning" data-testid="archived-badge">{{ t('lists.archivedBadge') }}</StatusBadge>
            </p>
          </div>
          <div v-if="list.canManage" class="head__actions">
            <BaseButton variant="secondary" data-testid="edit-list" @click="startEditList">{{ t('common.edit') }}</BaseButton>
            <BaseButton variant="secondary" data-testid="archive-list" @click="setArchived(!archived)">{{ archived ? t('lists.unarchive') : t('lists.archive') }}</BaseButton>
            <BaseButton v-if="!confirmingDelete" variant="ghost" data-testid="delete-list" @click="confirmingDelete = true">{{ t('common.delete') }}</BaseButton>
          </div>
        </header>

        <div v-if="confirmingDelete" class="confirm" role="alertdialog" :aria-label="t('lists.deleteConfirmTitle')" data-testid="delete-list-confirm">
          <p>{{ t('lists.deleteConfirm', { title: list.title }) }}</p>
          <div class="confirm__actions">
            <BaseButton variant="secondary" data-testid="confirm-delete-list" @click="deleteList">{{ t('lists.deleteConfirmAction') }}</BaseButton>
            <BaseButton variant="ghost" @click="confirmingDelete = false">{{ t('common.cancel') }}</BaseButton>
          </div>
        </div>

        <form v-if="editingList" class="edit" novalidate data-testid="list-edit-form" @submit.prevent="saveList" @keydown.esc="editingList = false">
          <div class="field">
            <label for="edit-list-title" class="field__label">{{ t('lists.form.title') }}</label>
            <input id="edit-list-title" v-model="listForm.title" class="field__input" type="text" maxlength="80" autocomplete="off" :aria-invalid="!!(listErrors.title || listServerErrors.title)">
            <p v-if="listErrors.title || listServerErrors.title" class="field__error" role="alert">{{ listErrors.title ? t(listErrors.title) : listServerErrors.title }}</p>
          </div>
          <div class="field">
            <label for="edit-list-description" class="field__label">{{ t('lists.form.description') }}</label>
            <textarea id="edit-list-description" v-model="listForm.description" class="field__input field__input--area" rows="2" maxlength="300" />
            <p v-if="listErrors.description || listServerErrors.description" class="field__error" role="alert">{{ listErrors.description ? t(listErrors.description) : listServerErrors.description }}</p>
          </div>
          <div class="confirm__actions">
            <BaseButton type="submit" :loading="listBusy" data-testid="save-list">{{ t('common.save') }}</BaseButton>
            <BaseButton variant="secondary" @click="editingList = false">{{ t('common.cancel') }}</BaseButton>
          </div>
        </form>

        <ListProgress :done="list.doneCount" :total="list.itemCount" :wishlist="wishlist" />

        <p v-if="wishlist && list.ownerOnlyView" class="notice" data-testid="owner-note">{{ t('lists.wishlist.ownerNote') }}</p>
        <p v-else-if="wishlist" class="notice notice--muted" data-testid="visitor-note">{{ t('lists.wishlist.visitorNote') }}</p>
        <p v-if="archived" class="notice notice--muted">{{ t('lists.archivedNote') }}</p>
      </BaseCard>

      <BaseCard>
        <form v-if="!archived" class="add" novalidate data-testid="add-item-form" @submit.prevent="addItem">
          <div class="add__row">
            <div class="field add__text">
              <label for="new-item-text" class="field__label">{{ t('lists.item.addLabel') }}</label>
              <input
                id="new-item-text"
                v-model="form.text"
                class="field__input"
                type="text"
                maxlength="200"
                autocomplete="off"
                enterkeyhint="done"
                :disabled="full"
                :placeholder="t('lists.item.addPlaceholder')"
                :aria-invalid="!!textMessage"
                :aria-describedby="textMessage ? 'new-item-text-error' : undefined"
                data-testid="new-item-text"
              >
            </div>
            <BaseButton type="submit" :loading="adding" :disabled="full" class="add__submit" data-testid="add-item">{{ t('lists.item.add') }}</BaseButton>
          </div>
          <p v-if="textMessage" id="new-item-text-error" class="field__error" role="alert" data-testid="error-text">{{ textMessage }}</p>
          <p v-if="full" class="field__hint">{{ t('lists.item.full', { max: maxItemsPerList }) }}</p>
          <details class="details" :open="detailsOpen" @toggle="detailsOpen = ($event.target as HTMLDetailsElement).open">
            <summary class="details__summary" data-testid="more-details">{{ t('lists.item.moreDetails') }}</summary>
            <ListItemFields :form="form" :errors="formErrors" :server-errors="formServerErrors" id-prefix="new-item" :wishlist="wishlist" :members="members" :currency="currency" />
          </details>
        </form>

        <p class="visually-hidden" role="status" aria-live="polite" data-testid="live-status">{{ announcement }}</p>
        <p v-if="actionError" class="field__error" role="alert" data-testid="list-error">{{ actionError }}</p>

        <EmptyState v-if="!items.length" :title="t(`lists.itemsEmpty.${list.kind}Title`)" :hint="t(`lists.itemsEmpty.${list.kind}Hint`)" data-testid="items-empty" />

        <section v-if="groups.open.length" :aria-labelledby="'open-title'">
          <h3 id="open-title" class="section__title">{{ t(`lists.sections.${list.kind}.open`) }} <span class="count">{{ groups.open.length }}</span></h3>
          <ul class="items" data-testid="open-items">
            <template v-for="(item, index) in groups.open" :key="item.id">
              <li v-if="editingId === item.id" class="edit-row">
<ListItemEditor
                :item="item"
                :wishlist="wishlist"
                :members="members"
                :currency="currency"
                :save="(body: ItemBody) => saveItem(item, body)"
                @cancel="editingId = null"
              />
              </li>
              <ListItemRow
                v-else
                :item="item"
                :kind="list.kind"
                :can-toggle="canToggle(item)"
                :toggle-label="toggleLabel(item)"
                :reservation="stateOf(item)"
                :can-release="isAdmin"
                :reorderable="!archived && groups.open.length > 1"
                :can-up="index > 0"
                :can-down="index < groups.open.length - 1"
                :show-done-date="false"
                :busy="busyIds.has(item.id)"
                :currency="currency"
                @toggle="toggle(item)"
                @edit="editingId = item.id"
                @remove="removeItem(item)"
                @up="move(item, -1)"
                @down="move(item, 1)"
                @reserve="reserve(item, false)"
                @release="reserve(item, true)"
                @drag-start="draggingId = item.id"
                @drop-on="dropOn(item)"
                @drag-end="draggingId = null"
              />
            </template>
          </ul>
        </section>

        <section v-if="completed.length" aria-labelledby="done-title" data-testid="completed-section">
          <div class="section__head">
            <h3 id="done-title" class="section__title">{{ t(`lists.sections.${list.kind}.done`) }} <span class="count">{{ completed.length }}</span></h3>
            <template v-if="canClear">
              <BaseButton v-if="!confirmingClear" variant="secondary" data-testid="clear-completed" @click="confirmingClear = true">{{ t('lists.clearCompleted') }}</BaseButton>
              <div v-else class="confirm__actions" role="group" :aria-label="t('lists.clearCompleted')">
                <BaseButton variant="secondary" data-testid="confirm-clear" @click="clearCompleted">{{ t('lists.clearConfirm', completed.length) }}</BaseButton>
                <BaseButton variant="ghost" @click="confirmingClear = false">{{ t('common.cancel') }}</BaseButton>
              </div>
            </template>
          </div>
          <ul class="items" data-testid="done-items">
            <template v-for="item in completed" :key="item.id">
              <li v-if="editingId === item.id" class="edit-row">
<ListItemEditor
                :item="item"
                :wishlist="wishlist"
                :members="members"
                :currency="currency"
                :save="(body: ItemBody) => saveItem(item, body)"
                @cancel="editingId = null"
              />
              </li>
              <ListItemRow
                v-else
                :item="item"
                :kind="list.kind"
                :can-toggle="canToggle(item)"
                :toggle-label="toggleLabel(item)"
                :reservation="stateOf(item)"
                :can-release="isAdmin"
                :reorderable="false"
                :can-up="false"
                :can-down="false"
                :show-done-date="list.kind === 'BucketList'"
                :busy="busyIds.has(item.id)"
                :currency="currency"
                @toggle="toggle(item)"
                @edit="editingId = item.id"
                @remove="removeItem(item)"
                @reserve="reserve(item, false)"
                @release="reserve(item, true)"
              />
            </template>
          </ul>
        </section>
      </BaseCard>
    </template>
  </div>
</template>

<style scoped>
.detail { display: grid; gap: var(--space-4); }
.head { display: grid; gap: var(--space-3); }
.head__title { margin: 0; overflow-wrap: anywhere; }
.head__owner { margin: var(--space-1) 0 0; font-weight: 600; }
.head__description { margin: var(--space-1) 0 0; color: var(--text-muted); overflow-wrap: anywhere; }
.head__badges { margin: var(--space-2) 0 0; display: flex; flex-wrap: wrap; gap: var(--space-2); }
.head__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.notice { margin: var(--space-3) 0 0; padding: var(--space-3); border-radius: var(--radius-md); background: var(--surface-2); border: 1px solid var(--border); }
.notice--muted { color: var(--text-muted); }
.confirm { display: grid; gap: var(--space-2); margin: var(--space-3) 0; padding: var(--space-3); border: 1px solid var(--danger); border-radius: var(--radius-md); }
.confirm p { margin: 0; }
.confirm__actions { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.edit { display: grid; gap: var(--space-3); margin: var(--space-3) 0; }
.field { display: grid; gap: var(--space-1); min-width: 0; }
.field__label { font-weight: 600; font-size: 0.9rem; }
.field__input {
  min-height: 44px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  font-size: 1rem;
  min-width: 0;
  width: 100%;
}
.field__input--area { padding: var(--space-3); resize: vertical; }
.field__input[aria-invalid='true'] { border-color: var(--danger); }
.field__error { margin: 0; color: var(--danger); font-size: 0.875rem; }
.field__hint { margin: 0; color: var(--text-muted); font-size: 0.85rem; }
.add { display: grid; gap: var(--space-2); margin-bottom: var(--space-3); }
.add__row { display: flex; align-items: flex-end; gap: var(--space-2); }
.add__text { flex: 1 1 auto; }
.add__submit { flex: none; }
.details__summary { display: flex; align-items: center; min-height: 44px; cursor: pointer; color: var(--accent); font-weight: 600; }
.section__head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: var(--space-2); margin-top: var(--space-4); }
.section__title { margin: var(--space-3) 0 0; font-size: 1rem; }
.section__head .section__title { margin: 0; }
.count { color: var(--text-muted); font-weight: 400; }
.items { list-style: none; margin: 0; padding: 0; }
</style>
