<script setup lang="ts">
import type { ListItem, ListKind, ReservationState } from '~/utils/lists'
import { hostOf, itemPriceText, safeHttpsUrl } from '~/utils/lists'

const props = defineProps<{
  item: ListItem
  kind: ListKind
  canToggle: boolean
  toggleLabel: string
  reservation: ReservationState
  canRelease: boolean
  reorderable: boolean
  canUp: boolean
  canDown: boolean
  showDoneDate: boolean
  busy: boolean
  currency: string
}>()

const emit = defineEmits<{
  toggle: []
  edit: []
  remove: []
  up: []
  down: []
  reserve: []
  release: []
  dragStart: []
  dropOn: []
  dragEnd: []
}>()

const { t, localeProperties } = useI18n()
const { who, name } = useAuthorText()
const locale = computed(() => localeProperties.value.language ?? 'en')
const link = computed(() => safeHttpsUrl(props.item.url))
const price = computed(() => itemPriceText(props.item, locale.value, props.currency))
const confirming = ref(false)
const dragOver = ref(false)

const dueText = computed(() => (props.item.dueDate ? formatDateKey(props.item.dueDate, locale.value) : ''))
const doneText = computed(() => {
  if (!props.showDoneDate || !props.item.doneAt) return ''
  const date = new Date(props.item.doneAt)
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleDateString(locale.value, { dateStyle: 'medium' })
})

function confirmRemove() {
  confirming.value = false
  emit('remove')
}
</script>

<template>
  <li
    class="row"
    :class="{ 'row--done': item.done, 'row--over': dragOver }"
    :draggable="reorderable"
    data-testid="list-item"
    :data-item-id="item.id"
    @dragstart="emit('dragStart')"
    @dragover.prevent="dragOver = true"
    @dragleave="dragOver = false"
    @drop.prevent="dragOver = false; emit('dropOn')"
    @dragend="dragOver = false; emit('dragEnd')"
  >
    <div class="row__main">
      <button
        v-if="canToggle"
        type="button"
        role="checkbox"
        class="check"
        :aria-checked="item.done"
        :aria-labelledby="`item-text-${item.id}`"
        :aria-describedby="`item-toggle-${item.id}`"
        data-testid="item-toggle"
        @click="emit('toggle')"
      >
        <svg v-if="item.done" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M5 12l5 5 9-10" /></svg>
      </button>
      <span v-else class="check check--static" aria-hidden="true">
        <svg v-if="item.done" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><path d="M5 12l5 5 9-10" /></svg>
      </span>
      <span :id="`item-toggle-${item.id}`" class="visually-hidden">{{ toggleLabel }}</span>

      <div class="body">
        <span :id="`item-text-${item.id}`" class="body__text" data-testid="item-text">{{ item.text }}</span>
        <p v-if="item.note" class="body__meta" data-testid="item-note">{{ item.note }}</p>
        <p class="chips">
          <a v-if="link" :href="link" target="_blank" rel="noopener noreferrer" class="chip chip--link" data-testid="item-link">{{ t('lists.item.openLink', { host: hostOf(link) }) }}<span class="visually-hidden"> {{ t('lists.item.newTab') }}</span></a>
          <span v-if="price" class="chip" data-testid="item-price-text">{{ price }}</span>
          <span v-if="item.assignee" class="chip" data-testid="item-assignee-text">{{ t('lists.item.assignedTo', { name: who(item.assignee) }) }}</span>
          <span v-if="dueText" class="chip" data-testid="item-due-text">{{ t('lists.item.due', { date: dueText }) }}</span>
          <span v-if="doneText" class="chip" data-testid="item-done-date">{{ t('lists.item.doneOn', { date: doneText }) }}</span>
          <span v-if="kind === 'Wishlist' && item.done" class="chip" data-testid="item-received">{{ t('lists.wishlist.received') }}</span>
        </p>
        <p v-if="reservation === 'other' && item.reservedBy" class="reserved" data-testid="reserved-other">{{ t('lists.wishlist.reservedBy', { name: name(item.reservedBy) }) }}</p>
        <p v-else-if="reservation === 'mine'" class="reserved reserved--mine" data-testid="reserved-mine">{{ t('lists.wishlist.reservedByYou') }}</p>
      </div>
    </div>

    <div class="actions">
      <BaseButton v-if="reservation === 'free'" variant="secondary" :disabled="busy" :aria-label="t('lists.wishlist.reserveLabel', { item: item.text })" data-testid="reserve" @click="emit('reserve')">{{ t('lists.wishlist.reserve') }}</BaseButton>
      <BaseButton v-if="(reservation === 'mine' || (reservation === 'other' && canRelease))" variant="secondary" :disabled="busy" :aria-label="t('lists.wishlist.releaseLabel', { item: item.text })" data-testid="release" @click="emit('release')">{{ t('lists.wishlist.release') }}</BaseButton>
      <template v-if="reorderable">
        <BaseButton variant="ghost" :disabled="!canUp || busy" :aria-label="t('lists.item.moveUpLabel', { item: item.text })" data-testid="move-up" @click="emit('up')">{{ t('lists.item.moveUp') }}</BaseButton>
        <BaseButton variant="ghost" :disabled="!canDown || busy" :aria-label="t('lists.item.moveDownLabel', { item: item.text })" data-testid="move-down" @click="emit('down')">{{ t('lists.item.moveDown') }}</BaseButton>
      </template>
      <template v-if="item.canManage">
        <BaseButton variant="ghost" :aria-label="t('lists.item.editLabel', { item: item.text })" data-testid="edit-item" @click="emit('edit')">{{ t('common.edit') }}</BaseButton>
        <BaseButton v-if="!confirming" variant="ghost" :aria-label="t('lists.item.deleteLabel', { item: item.text })" data-testid="delete-item" @click="confirming = true">{{ t('common.delete') }}</BaseButton>
        <template v-else>
          <BaseButton variant="secondary" :aria-label="t('lists.item.confirmDeleteLabel', { item: item.text })" data-testid="confirm-delete-item" @click="confirmRemove">{{ t('lists.item.confirmDelete') }}</BaseButton>
          <BaseButton variant="ghost" @click="confirming = false">{{ t('common.cancel') }}</BaseButton>
        </template>
      </template>
    </div>
  </li>
</template>

<style scoped>
.row { display: grid; gap: var(--space-2); padding: var(--space-3) 0; border-bottom: 1px solid var(--border); min-width: 0; list-style: none; }
.row--over { outline: 2px dashed var(--accent); outline-offset: -2px; }
.row__main { display: flex; align-items: flex-start; gap: var(--space-3); min-width: 0; }
.check {
  flex: none;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 44px;
  height: 44px;
  padding: 0;
  border: 2px solid var(--border);
  border-radius: var(--radius-md);
  background: var(--surface);
  color: var(--accent-contrast);
  cursor: pointer;
}
.check[aria-checked='true'] { background: var(--accent); border-color: var(--accent); }
.check--static { cursor: default; border-style: dashed; color: var(--text-muted); }
.body { display: grid; gap: var(--space-1); min-width: 0; flex: 1 1 auto; padding-top: 10px; }
.body__text { overflow-wrap: anywhere; font-weight: 600; }
.row--done .body__text { text-decoration: line-through; color: var(--text-muted); }
.body__meta { margin: 0; color: var(--text-muted); font-size: 0.9rem; overflow-wrap: anywhere; white-space: pre-line; }
.chips { margin: 0; display: flex; flex-wrap: wrap; gap: var(--space-2); }
.chip { display: inline-flex; align-items: center; min-height: 24px; padding: 0 var(--space-2); border-radius: 999px; border: 1px solid var(--border); background: var(--surface-2); font-size: 0.8rem; color: var(--text); }
.chip--link { min-height: 44px; padding: 0 var(--space-3); color: var(--accent); text-decoration: underline; }
.reserved { margin: 0; font-size: 0.9rem; font-weight: 600; color: var(--text-muted); }
.reserved--mine { color: var(--accent); }
.actions { display: flex; flex-wrap: wrap; gap: var(--space-1); padding-left: calc(44px + var(--space-3)); }
.actions :deep(.btn) { padding: 0 var(--space-3); min-width: 44px; }
</style>
