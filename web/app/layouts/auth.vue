<script setup lang="ts">
const { t, locale, locales, setLocale } = useI18n()
</script>

<template>
  <div class="auth">
    <a href="#main" class="skip-link">{{ t('common.skipToContent') }}</a>
    <header class="auth__top">
      <NuxtLink to="/" class="brand">{{ t('app.name') }}</NuxtLink>
      <div>
        <label class="visually-hidden" for="auth-locale">{{ t('common.language') }}</label>
        <select id="auth-locale" class="select" :value="locale" @change="setLocale(($event.target as HTMLSelectElement).value as 'en' | 'nl')">
          <option v-for="item in locales" :key="typeof item === 'string' ? item : item.code" :value="typeof item === 'string' ? item : item.code">
            {{ typeof item === 'string' ? item : item.name }}
          </option>
        </select>
      </div>
    </header>
    <main id="main" class="auth__main" tabindex="-1">
      <slot />
    </main>
  </div>
</template>

<style scoped>
.auth { min-height: 100vh; min-height: 100dvh; display: grid; grid-template-rows: auto 1fr; }
.auth__top { display: flex; justify-content: space-between; align-items: center; padding: var(--space-4); }
.brand { display: inline-flex; align-items: center; min-height: 44px; font-weight: 800; font-size: 1.25rem; color: var(--text); text-decoration: none; }
.auth__main { display: grid; place-items: start center; padding: var(--space-4); outline: none; }
.select { min-height: 44px; padding: 0 var(--space-3); border-radius: var(--radius-md); border: 1px solid var(--border); background: var(--surface-2); color: var(--text); font: inherit; }
</style>
