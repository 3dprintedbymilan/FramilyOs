<script setup lang="ts">
import type { Attendee, EventItem, RsvpStatus } from '~/utils/events'
import type { FeedAuthor } from '~/utils/feed'
import type { SpaceMember } from '~/utils/spaces'

const props = defineProps<{ spaceId: string, eventId: string }>()

const router = useRouter()
const { t, localeProperties } = useI18n()
const { user } = useAuth()
const eventsApi = useEventsApi(props.spaceId)

const event = ref<EventItem | null>(null)
const loading = ref(true)
const notFound = ref(false)
const failed = ref(false)

const attendees = ref<Attendee[]>([])
const members = ref<SpaceMember[]>([])
const exclusions = ref<FeedAuthor[]>([])
const peopleFailed = ref(false)

const rsvpBusy = ref<RsvpStatus | 'clear' | null>(null)
const rsvpError = ref('')
const manageError = ref('')
const manageBusy = ref(false)
const capacityDraft = ref('')
const capacityError = ref('')

const removeTarget = ref<{ userId: string, name: string } | null>(null)
const removeOpen = ref(false)
const deleteOpen = ref(false)

const locale = computed(() => localeProperties.value.language ?? 'en')
const when = computed(() => (event.value ? formatEventWhen(event.value, locale.value) : null))
const full = computed(() => (event.value ? isFull(event.value) : false))
const groups = computed(() => groupAttendees(attendees.value, members.value, exclusions.value.map((author) => author.userId)))
const myId = computed(() => user.value?.id)

const counts: Record<RsvpStatus, 'goingCount' | 'maybeCount' | 'declinedCount'> = {
  Going: 'goingCount',
  Maybe: 'maybeCount',
  Declined: 'declinedCount',
}

function syncDrafts() {
  capacityDraft.value = event.value?.capacity === null || event.value?.capacity === undefined ? '' : String(event.value.capacity)
}

async function loadAttendees() {
  try {
    attendees.value = await eventsApi.attendees(props.eventId)
    peopleFailed.value = false
  }
  catch {
    peopleFailed.value = true
  }
}

async function loadPeople() {
  const manage = !!event.value?.canManage
  const [list, memberList, excluded] = await Promise.allSettled([
    eventsApi.attendees(props.eventId),
    eventsApi.members(),
    manage ? eventsApi.exclusions(props.eventId) : Promise.resolve<FeedAuthor[]>([]),
  ])
  peopleFailed.value = list.status === 'rejected' || memberList.status === 'rejected'
  if (list.status === 'fulfilled') attendees.value = list.value
  if (memberList.status === 'fulfilled') members.value = memberList.value
  if (excluded.status === 'fulfilled') exclusions.value = excluded.value
}

async function refreshEvent() {
  try {
    event.value = await eventsApi.get(props.eventId)
    syncDrafts()
  }
  catch {
    // keep the last known state
  }
}

async function load() {
  loading.value = true
  notFound.value = false
  failed.value = false
  try {
    event.value = await eventsApi.get(props.eventId)
    syncDrafts()
  }
  catch (caught) {
    const status = toApiError(caught).status
    if (status === 404 || status === 403) notFound.value = true
    else failed.value = true
    loading.value = false
    return
  }
  loading.value = false
  await loadPeople()
}

function rsvpMessage(caught: unknown): string {
  const error = toApiError(caught)
  if (error.code === 'event_full') return t('events.detail.errors.full')
  if (error.code === 'rsvp_closed') return t('events.detail.errors.closed')
  if (error.status === 403 || error.status === 404) return t('events.detail.errors.forbidden')
  return t('events.detail.errors.generic')
}

async function respond(status: RsvpStatus) {
  if (rsvpBusy.value || !event.value) return
  rsvpBusy.value = status
  rsvpError.value = ''
  try {
    event.value = await eventsApi.setRsvp(props.eventId, status)
    await loadAttendees()
  }
  catch (caught) {
    rsvpError.value = rsvpMessage(caught)
    if (toApiError(caught).status === 409) await refreshEvent()
  }
  finally {
    rsvpBusy.value = null
  }
}

async function clearResponse() {
  if (rsvpBusy.value) return
  rsvpBusy.value = 'clear'
  rsvpError.value = ''
  try {
    await eventsApi.clearRsvp(props.eventId)
    await refreshEvent()
    await loadAttendees()
  }
  catch (caught) {
    rsvpError.value = rsvpMessage(caught)
    if (toApiError(caught).status === 409) await refreshEvent()
  }
  finally {
    rsvpBusy.value = null
  }
}

async function updateEvent(overrides: Parameters<typeof eventToBody>[1]): Promise<boolean> {
  if (!event.value) return false
  manageBusy.value = true
  manageError.value = ''
  try {
    event.value = await eventsApi.update(props.eventId, eventToBody(event.value, overrides))
    syncDrafts()
    return true
  }
  catch (caught) {
    const error = toApiError(caught)
    manageError.value = error.fields.capacity || t('events.manage.failed')
    return false
  }
  finally {
    manageBusy.value = false
  }
}

function toggleClosed() {
  if (event.value) void updateEvent({ rsvpClosed: !event.value.rsvpClosed })
}

async function saveCapacity() {
  capacityError.value = ''
  const text = String(capacityDraft.value ?? '').trim()
  let capacity: number | null = null
  if (text) {
    if (!/^\d+$/.test(text) || Number(text) < minCapacity || Number(text) > maxCapacity) {
      capacityError.value = t('events.form.validation.capacityRange')
      return
    }
    capacity = Number(text)
  }
  await updateEvent({ capacity })
}

function askRemove(userId: string, name: string) {
  removeTarget.value = { userId, name }
  removeOpen.value = true
}

async function confirmRemove() {
  const target = removeTarget.value
  if (!target) return
  manageBusy.value = true
  manageError.value = ''
  try {
    await eventsApi.removeAttendee(props.eventId, target.userId)
    removeOpen.value = false
    await refreshEvent()
    await loadPeople()
  }
  catch {
    removeOpen.value = false
    manageError.value = t('events.manage.failed')
  }
  finally {
    manageBusy.value = false
  }
}

async function restore(userId: string) {
  manageBusy.value = true
  manageError.value = ''
  try {
    await eventsApi.restoreAttendee(props.eventId, userId)
    await refreshEvent()
    await loadPeople()
  }
  catch {
    manageError.value = t('events.manage.failed')
  }
  finally {
    manageBusy.value = false
  }
}

async function confirmDelete() {
  manageBusy.value = true
  manageError.value = ''
  try {
    await eventsApi.remove(props.eventId)
    deleteOpen.value = false
    await router.push(`/spaces/${props.spaceId}/events`)
  }
  catch {
    deleteOpen.value = false
    manageError.value = t('events.manage.failed')
  }
  finally {
    manageBusy.value = false
  }
}

useHead({ title: computed(() => event.value?.title ?? t('nav.events')) })

onMounted(() => {
  void load()
})
</script>

<template>
  <div class="detail">
    <NuxtLink :to="`/spaces/${spaceId}/events`" class="tap-link">{{ t('events.detail.back') }}</NuxtLink>

    <LoadingState v-if="loading" />
    <BaseCard v-else-if="notFound" data-testid="event-not-found">
      <EmptyState :title="t('events.detail.notFoundTitle')" :hint="t('events.detail.notFoundHint')">
        <NuxtLink :to="`/spaces/${spaceId}/events`">{{ t('events.detail.back') }}</NuxtLink>
      </EmptyState>
    </BaseCard>
    <BaseCard v-else-if="failed || !event"><ErrorState @retry="load" /></BaseCard>

    <template v-else>
      <img v-if="event.coverImageUrl" :src="event.coverImageUrl" alt="" class="cover" data-testid="event-cover">

      <BaseCard>
        <h2 data-testid="event-heading">{{ event.title }}</h2>
        <dl class="facts">
          <div>
            <dt>{{ t('events.detail.when') }}</dt>
            <dd data-testid="event-when">
              <time :datetime="event.startsAt">{{ when!.text }}</time>
              <span v-if="when!.zoneLabel"> ({{ when!.zoneLabel }})</span>
              <StatusBadge v-if="event.allDay">{{ t('events.allDay') }}</StatusBadge>
            </dd>
          </div>
          <div v-if="event.location">
            <dt>{{ t('events.detail.where') }}</dt>
            <dd data-testid="event-location">{{ event.location }}</dd>
          </div>
        </dl>
        <CalendarBusyHint v-if="!isPast(event)" :starts-at="event.startsAt" :ends-at="event.endsAt" />
        <p class="organizer">{{ t('events.detail.organizer', { name: event.createdBy.displayName }) }}</p>
        <p v-if="event.description" class="description" data-testid="event-description">{{ event.description }}</p>
      </BaseCard>

      <BaseCard data-testid="rsvp-card">
        <h3>{{ t('events.detail.rsvpTitle') }}</h3>
        <div class="rsvp" role="group" :aria-label="t('events.detail.rsvpGroup')">
          <BaseButton
            v-for="status in rsvpStatuses"
            :key="status"
            :variant="event.myRsvp === status ? 'primary' : 'secondary'"
            :aria-pressed="event.myRsvp === status"
            :loading="rsvpBusy === status"
            :disabled="!!rsvpBusy || event.rsvpClosed || (status === 'Going' && full && event.myRsvp !== 'Going')"
            :data-testid="`rsvp-${status.toLowerCase()}`"
            @click="respond(status)"
          >
            <span>{{ t(`events.status.${status}`) }}</span>
            <span class="count" :data-testid="`count-${status.toLowerCase()}`">{{ event[counts[status]] }}</span>
          </BaseButton>
        </div>
        <p v-if="event.capacity !== null" class="muted" data-testid="capacity-line">{{ t('events.detail.capacityLine', { going: event.goingCount, capacity: event.capacity }) }}</p>
        <p v-if="event.rsvpClosed" class="notice" data-testid="rsvp-closed-notice">{{ t('events.detail.closedNotice') }}</p>
        <p v-else-if="full && event.myRsvp !== 'Going'" class="notice" data-testid="rsvp-full-notice">{{ t('events.detail.fullNotice') }}</p>
        <p v-if="rsvpError" class="error" role="alert" data-testid="rsvp-error">{{ rsvpError }}</p>
        <BaseButton
          v-if="event.myRsvp && !event.rsvpClosed"
          variant="ghost"
          :loading="rsvpBusy === 'clear'"
          :disabled="!!rsvpBusy"
          data-testid="rsvp-clear"
          @click="clearResponse"
        >
          {{ t('events.detail.removeRsvp') }}
        </BaseButton>
      </BaseCard>

      <BaseCard data-testid="attendees">
        <h3>{{ t('events.detail.attendees') }}</h3>
        <p v-if="peopleFailed" class="error" role="alert">
          {{ t('events.detail.attendeesFailed') }}
          <BaseButton variant="secondary" @click="loadPeople">{{ t('states.retry') }}</BaseButton>
        </p>
        <div v-for="group in (['Going', 'Maybe', 'Declined'] as const)" :key="group" class="group" :data-testid="`group-${group.toLowerCase()}`">
          <h4>{{ t(`events.detail.group${group}`, { n: groups[group].length }) }}</h4>
          <p v-if="!groups[group].length" class="muted">{{ t('events.detail.nobody') }}</p>
          <ul v-else class="people">
            <li v-for="attendee in groups[group]" :key="attendee.user.userId" class="person" data-testid="attendee">
              <MemberAvatar :name="attendee.user.displayName" />
              <span class="person__name">{{ attendee.user.displayName }}<span v-if="attendee.user.userId === myId" class="you"> ({{ t('events.detail.you') }})</span></span>
              <BaseButton
                v-if="event.canManage && attendee.user.userId !== myId && attendee.user.userId !== event.createdBy.userId"
                variant="ghost"
                :aria-label="t('events.manage.removeLabel', { name: attendee.user.displayName })"
                @click="askRemove(attendee.user.userId, attendee.user.displayName)"
              >
                {{ t('events.manage.remove') }}
              </BaseButton>
            </li>
          </ul>
        </div>
        <div class="group" data-testid="group-pending">
          <h4>{{ t('events.detail.groupPending', { n: groups.pending.length }) }}</h4>
          <ul v-if="groups.pending.length" class="people">
            <li v-for="member in groups.pending" :key="member.userId" class="person" data-testid="pending-member">
              <MemberAvatar :name="member.displayName" />
              <span class="person__name">{{ member.displayName }}<span v-if="member.userId === myId" class="you"> ({{ t('events.detail.you') }})</span></span>
              <BaseButton
                v-if="event.canManage && member.userId !== myId && member.userId !== event.createdBy.userId"
                variant="ghost"
                :aria-label="t('events.manage.removeLabel', { name: member.displayName })"
                @click="askRemove(member.userId, member.displayName)"
              >
                {{ t('events.manage.remove') }}
              </BaseButton>
            </li>
          </ul>
        </div>
      </BaseCard>

      <BaseCard v-if="event.canManage" data-testid="organizer-panel">
        <h3>{{ t('events.manage.title') }}</h3>
        <div class="manage">
          <NuxtLink :to="`/spaces/${spaceId}/events/${event.id}/edit`" class="edit" data-testid="edit-event">{{ t('events.manage.edit') }}</NuxtLink>
          <BaseButton variant="secondary" :disabled="manageBusy" data-testid="toggle-rsvp" @click="toggleClosed">
            {{ event.rsvpClosed ? t('events.manage.openRsvp') : t('events.manage.closeRsvp') }}
          </BaseButton>
        </div>

        <form class="capacity" novalidate @submit.prevent="saveCapacity">
          <BaseInput id="manage-capacity" v-model="capacityDraft" type="number" :label="t('events.manage.capacity')" :error="capacityError" />
          <BaseButton type="submit" variant="secondary" :disabled="manageBusy" data-testid="save-capacity">{{ t('events.manage.saveCapacity') }}</BaseButton>
        </form>
        <p class="muted">{{ t('events.manage.capacityHint') }}</p>

        <div class="group" data-testid="exclusions">
          <h4>{{ t('events.manage.excluded') }}</h4>
          <p v-if="!exclusions.length" class="muted">{{ t('events.manage.noneExcluded') }}</p>
          <ul v-else class="people">
            <li v-for="author in exclusions" :key="author.userId" class="person" data-testid="excluded-member">
              <MemberAvatar :name="author.displayName" />
              <span class="person__name">{{ author.displayName }}</span>
              <BaseButton variant="ghost" :disabled="manageBusy" :aria-label="t('events.manage.restoreLabel', { name: author.displayName })" @click="restore(author.userId)">
                {{ t('events.manage.restore') }}
              </BaseButton>
            </li>
          </ul>
        </div>

        <p v-if="manageError" class="error" role="alert" data-testid="manage-error">{{ manageError }}</p>
        <BaseButton variant="secondary" class="danger" data-testid="delete-event" @click="deleteOpen = true">{{ t('events.manage.delete') }}</BaseButton>
      </BaseCard>
    </template>

    <BaseDialog v-model="removeOpen" :title="t('events.manage.removeTitle', { name: removeTarget?.name ?? '' })">
      <p>{{ t('events.manage.removeText', { name: removeTarget?.name ?? '' }) }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="removeOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="manageBusy" data-testid="confirm-remove" @click="confirmRemove">{{ t('common.confirm') }}</BaseButton>
      </template>
    </BaseDialog>

    <BaseDialog v-model="deleteOpen" :title="t('events.manage.deleteTitle')">
      <p>{{ t('events.manage.deleteText') }}</p>
      <template #actions>
        <BaseButton variant="secondary" @click="deleteOpen = false">{{ t('common.cancel') }}</BaseButton>
        <BaseButton :loading="manageBusy" class="danger" data-testid="confirm-delete" @click="confirmDelete">{{ t('events.manage.delete') }}</BaseButton>
      </template>
    </BaseDialog>
  </div>
</template>

<style scoped>
.detail { display: grid; gap: var(--space-4); }
.detail h2, .detail h3, .detail h4 { margin: 0 0 var(--space-3); }
.detail h2 { overflow-wrap: anywhere; }
.detail h4 { font-size: 0.95rem; margin-bottom: var(--space-2); }
.cover { display: block; width: 100%; height: auto; max-height: 60vh; object-fit: contain; border-radius: var(--radius-lg); background: var(--surface-2); }
.facts { display: grid; gap: var(--space-3); margin: 0 0 var(--space-3); }
.facts dt { font-size: 0.8rem; font-weight: 700; color: var(--text-muted); text-transform: uppercase; }
.facts dd { margin: 0; overflow-wrap: anywhere; }
.organizer { margin: 0 0 var(--space-3); color: var(--text-muted); }
.description { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
.rsvp { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: var(--space-2); }
.rsvp .count { margin-left: var(--space-2); font-variant-numeric: tabular-nums; opacity: 0.85; }
@media (max-width: 420px) {
  .rsvp :deep(.btn) { flex-direction: column; gap: 0; padding: var(--space-2); }
  .rsvp .count { margin-left: 0; }
}
.muted { margin: var(--space-2) 0 0; color: var(--text-muted); font-size: 0.9rem; }
.notice { margin: var(--space-2) 0 0; color: var(--warning); font-weight: 600; }
.error { margin: var(--space-2) 0 0; color: var(--danger); }
.group { margin-top: var(--space-4); }
.group:first-of-type { margin-top: 0; }
.people { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-1); }
.person { display: flex; align-items: center; gap: var(--space-3); min-height: 44px; }
.person__name { flex: 1; min-width: 0; overflow-wrap: anywhere; }
.you { color: var(--text-muted); }
.manage { display: flex; flex-wrap: wrap; gap: var(--space-3); margin-bottom: var(--space-4); }
.edit {
  display: inline-flex;
  align-items: center;
  min-height: 44px;
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  background: var(--accent);
  color: var(--accent-contrast);
  font-weight: 600;
  text-decoration: none;
}
.capacity { display: flex; flex-wrap: wrap; align-items: flex-end; gap: var(--space-3); }
.capacity :deep(.field) { flex: 1 1 160px; }
.danger { color: var(--danger); border-color: var(--danger); margin-top: var(--space-4); }
</style>
