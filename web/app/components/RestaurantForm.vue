<script setup lang="ts">
import type { Restaurant, RestaurantFormErrors, RestaurantFormField, RestaurantFormState } from '~/utils/restaurants'
import { buildRestaurantBody, emptyRestaurantForm, priceLevels, priceText, restaurantToForm, validateRestaurantForm } from '~/utils/restaurants'
import { hasTripErrors } from '~/utils/trips'

const props = defineProps<{
  idPrefix: string
  restaurant?: Restaurant | null
  save: (body: ReturnType<typeof buildRestaurantBody>) => Promise<RestaurantFormErrors | null>
}>()
const emit = defineEmits<{ cancel: [] }>()

const { t } = useI18n()
const form = reactive<RestaurantFormState>(props.restaurant ? restaurantToForm(props.restaurant) : emptyRestaurantForm())
const errors = ref<RestaurantFormErrors>({})
const serverErrors = ref<RestaurantFormErrors>({})
const busy = ref(false)

const id = (field: string) => `${props.idPrefix}-${field}`
const message = (slot: RestaurantFormField) => (errors.value[slot] ? t(errors.value[slot]!) : serverErrors.value[slot] ?? '')
const order: RestaurantFormField[] = ['name', 'cuisine', 'city', 'url', 'notes']

onMounted(() => {
  document.getElementById(id('name'))?.focus()
})

async function submit() {
  if (busy.value) return
  serverErrors.value = {}
  errors.value = validateRestaurantForm(form)
  const first = order.find((field) => errors.value[field])
  if (first) {
    document.getElementById(id(first))?.focus()
    return
  }
  busy.value = true
  try {
    const result = await props.save(buildRestaurantBody(form))
    if (result && hasTripErrors(result)) serverErrors.value = result
  }
  finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="tp-stack panel" novalidate :data-testid="restaurant ? 'edit-restaurant-form' : 'add-restaurant-form'" @submit.prevent="submit" @keydown.esc="emit('cancel')">
    <div class="tp-field">
      <label :for="id('name')" class="tp-label">{{ t('restaurants.form.name') }}</label>
      <input :id="id('name')" v-model="form.name" class="tp-input" type="text" maxlength="100" autocomplete="off" :aria-invalid="!!message('name')" :aria-describedby="message('name') ? id('name-error') : undefined" data-testid="restaurant-name">
      <p v-if="message('name')" :id="id('name-error')" class="tp-error" role="alert" data-testid="error-name">{{ message('name') }}</p>
    </div>
    <div class="tp-grid2">
      <div class="tp-field">
        <label :for="id('cuisine')" class="tp-label">{{ t('restaurants.form.cuisine') }}</label>
        <input :id="id('cuisine')" v-model="form.cuisine" class="tp-input" type="text" maxlength="40" autocomplete="off" :aria-invalid="!!message('cuisine')" data-testid="restaurant-cuisine">
        <p v-if="message('cuisine')" class="tp-error" role="alert">{{ message('cuisine') }}</p>
      </div>
      <div class="tp-field">
        <label :for="id('city')" class="tp-label">{{ t('restaurants.form.city') }}</label>
        <input :id="id('city')" v-model="form.city" class="tp-input" type="text" maxlength="60" autocomplete="off" :aria-invalid="!!message('city')" data-testid="restaurant-city">
        <p v-if="message('city')" class="tp-error" role="alert">{{ message('city') }}</p>
      </div>
    </div>
    <fieldset class="levels">
      <legend class="tp-label">{{ t('restaurants.form.price') }}</legend>
      <div class="tp-chips">
        <button type="button" class="tp-chip" :aria-pressed="form.priceLevel === null" data-testid="price-none" @click="form.priceLevel = null">{{ t('restaurants.form.priceUnknown') }}</button>
        <button v-for="level in priceLevels" :key="level" type="button" class="tp-chip" :aria-pressed="form.priceLevel === level" :aria-label="t('restaurants.priceLabel', { level })" :data-testid="`price-${level}`" @click="form.priceLevel = level">{{ priceText(level) }}</button>
      </div>
    </fieldset>
    <div class="tp-field">
      <label :for="id('url')" class="tp-label">{{ t('restaurants.form.url') }}</label>
      <input :id="id('url')" v-model="form.url" class="tp-input" type="url" inputmode="url" autocomplete="off" :aria-invalid="!!message('url')" data-testid="restaurant-url">
      <p v-if="message('url')" class="tp-error" role="alert" data-testid="error-url">{{ message('url') }}</p>
    </div>
    <div class="tp-field">
      <label :for="id('notes')" class="tp-label">{{ t('restaurants.form.notes') }}</label>
      <textarea :id="id('notes')" v-model="form.notes" class="tp-input tp-input--area" rows="2" maxlength="500" :aria-invalid="!!message('notes')" />
      <p v-if="message('notes')" class="tp-error" role="alert">{{ message('notes') }}</p>
    </div>
    <div class="tp-row">
      <BaseButton type="submit" :loading="busy" data-testid="save-restaurant">{{ restaurant ? t('common.save') : t('restaurants.add') }}</BaseButton>
      <BaseButton variant="secondary" @click="emit('cancel')">{{ t('common.cancel') }}</BaseButton>
    </div>
  </form>
</template>

<style scoped>
.panel { padding: var(--space-3); background: var(--surface-2); border: 1px solid var(--border); border-radius: var(--radius-md); }
.levels { border: 0; margin: 0; padding: 0; min-width: 0; display: grid; gap: var(--space-2); }
</style>
