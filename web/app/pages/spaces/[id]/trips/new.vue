<script setup lang="ts">
import type { Trip } from '~/utils/trips'

const { t } = useI18n()
const router = useRouter()
useHead({ title: t('trips.form.createTitle') })

function onSaved(trip: Trip) {
  void router.push(`/spaces/${trip.spaceId}/trips/${trip.id}`)
}
</script>

<template>
  <ModuleShell v-slot="{ spaceId }" module="trips">
    <NuxtLink :to="`/spaces/${spaceId}/trips`" class="back tp-tap" data-testid="back-to-trips">{{ t('trips.backToTrips') }}</NuxtLink>
    <h2>{{ t('trips.form.createTitle') }}</h2>
    <BaseCard>
      <TripForm :space-id="spaceId" @saved="onSaved" />
    </BaseCard>
  </ModuleShell>
</template>
