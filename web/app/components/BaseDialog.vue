<script setup lang="ts">
defineProps<{ title: string }>()
const open = defineModel<boolean>({ default: false })
const dialog = ref<HTMLDialogElement | null>(null)

watch(open, (value) => {
  const element = dialog.value
  if (!element) return
  if (value && !element.open) element.showModal()
  if (!value && element.open) element.close()
})
</script>

<template>
  <dialog ref="dialog" class="dialog" @close="open = false">
    <h2>{{ title }}</h2>
    <slot />
    <div class="dialog__actions">
      <slot name="actions">
        <BaseButton variant="secondary" @click="open = false">{{ $t('common.close') }}</BaseButton>
      </slot>
    </div>
  </dialog>
</template>

<style scoped>
.dialog {
  max-width: min(480px, calc(100vw - 32px));
  background: var(--surface);
  color: var(--text);
  border: 1px solid var(--border);
  border-radius: var(--radius-lg);
  padding: var(--space-5);
  box-shadow: var(--shadow);
}
.dialog::backdrop { background: rgb(10 6 18 / 60%); }
.dialog__actions { display: flex; justify-content: flex-end; gap: var(--space-2); margin-top: var(--space-4); }
</style>
