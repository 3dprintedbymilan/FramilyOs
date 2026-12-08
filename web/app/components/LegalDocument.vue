<script setup lang="ts">
import type { LegalSection } from '~/utils/legal'

const props = defineProps<{ kind: 'privacy' | 'terms', sections: LegalSection[] }>()
const { t } = useI18n()
const contactEmail = useRuntimeConfig().public.contactEmail as string
const title = computed(() => t(`legal.${props.kind}Title`))
useHead({ title })
</script>

<template>
  <article class="legal" :data-testid="`legal-${kind}`">
    <h1>{{ title }}</h1>
    <p class="muted">{{ t('legal.updated') }}</p>
    <section v-for="section in sections" :id="section.id" :key="section.id">
      <h2>{{ t(`legal.${kind}.${section.id}.title`) }}</h2>
      <p v-for="n in section.paragraphs" :key="`p${n}`">{{ t(`legal.${kind}.${section.id}.p${n}`) }}</p>
      <ul v-if="section.items">
        <li v-for="n in section.items" :key="`i${n}`">{{ t(`legal.${kind}.${section.id}.i${n}`) }}</li>
      </ul>
      <p v-if="kind === 'privacy' && section.id === 'deletion'">
        <NuxtLink to="/profile#delete-account" data-testid="legal-delete-link">{{ t('legal.deleteLink') }}</NuxtLink>
      </p>
    </section>
    <section id="contact">
      <h2>{{ t('legal.contactTitle') }}</h2>
      <p v-if="contactEmail"><a :href="`mailto:${contactEmail}`" data-testid="legal-contact">{{ contactEmail }}</a></p>
      <p v-else data-testid="legal-contact">{{ t('legal.contactPlaceholder') }}</p>
    </section>
    <p class="legal__other">
      <NuxtLink :to="kind === 'privacy' ? '/terms' : '/privacy'">{{ t(kind === 'privacy' ? 'legal.termsLink' : 'legal.privacyLink') }}</NuxtLink>
    </p>
  </article>
</template>

<style scoped>
.legal { width: min(720px, 100%); display: grid; gap: var(--space-3); }
.legal h1, .legal h2, .legal p { margin: 0; }
.legal h2 { margin-top: var(--space-3); font-size: 1.15rem; }
.legal ul { margin: 0; padding-left: var(--space-5); display: grid; gap: var(--space-1); }
.legal a { display: inline-flex; align-items: center; min-height: 44px; }
.muted { color: var(--text-muted); }
</style>
