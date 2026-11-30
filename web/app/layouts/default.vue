<script setup lang="ts">
import { navItems, primaryMobileKeys } from '~/utils/navigation'

const route = useRoute()
const { t, locale, locales, setLocale } = useI18n()
const { preference, cycle } = useTheme()
const { user, logout } = useAuth()

const { startPolling, stopPolling } = useNotifications()

onMounted(() => {
  watch(user, (current) => {
    if (current) startPolling()
    else stopPolling()
  }, { immediate: true })
})
onBeforeUnmount(stopPolling)

const drawerOpen = ref(false)
const moreOpen = ref(false)

const primaryItems = navItems.filter((item) => (primaryMobileKeys as readonly string[]).includes(item.key))
const moreItems = navItems.filter((item) => !(primaryMobileKeys as readonly string[]).includes(item.key))

function isActive(path: string) {
  return path === '/' ? route.path === '/' : route.path.startsWith(path)
}

watch(() => route.fullPath, () => {
  drawerOpen.value = false
  moreOpen.value = false
})

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Escape') {
    drawerOpen.value = false
    moreOpen.value = false
  }
}
</script>

<template>
  <div class="shell" @keydown="onKeydown">
    <a href="#main" class="skip-link">{{ t('common.skipToContent') }}</a>

    <header class="topbar">
      <button class="topbar__menu" type="button" :aria-expanded="drawerOpen" aria-controls="sidebar" @click="drawerOpen = !drawerOpen">
        <span class="visually-hidden">{{ t('common.menu') }}</span>
        <NavIcon path="M4 6h16M4 12h16M4 18h16" />
      </button>
      <NuxtLink to="/" class="brand"><BrandMark /><span class="brand__name">{{ t('app.name') }}</span></NuxtLink>
      <NotificationBell v-if="user" class="topbar__bell" />
      <NuxtLink v-if="user" to="/profile" class="topbar__me" data-testid="topbar-profile" :aria-label="t('nav.profile')">
        {{ user.displayName.charAt(0).toUpperCase() }}
      </NuxtLink>
      <div class="topbar__tools">
        <label class="visually-hidden" for="locale">{{ t('common.language') }}</label>
        <select id="locale" class="select" :value="locale" @change="setLocale(($event.target as HTMLSelectElement).value as 'en' | 'nl')">
          <option v-for="item in locales" :key="typeof item === 'string' ? item : item.code" :value="typeof item === 'string' ? item : item.code">
            {{ typeof item === 'string' ? item : item.name }}
          </option>
        </select>
        <button class="select" type="button" data-testid="theme-toggle" @click="cycle">
          {{ t('theme.label') }}: {{ t(`theme.${preference}`) }}
        </button>
        <button v-if="user" class="select" type="button" data-testid="logout" @click="logout">
          {{ user.displayName }} · {{ t('auth.logout') }}
        </button>
      </div>
    </header>

    <nav id="sidebar" class="sidebar" :class="{ 'sidebar--open': drawerOpen }" :aria-label="t('common.mainNavigation')">
      <ul>
        <li v-for="item in navItems" :key="item.key">
          <NuxtLink :to="item.path" class="nav-link" :aria-current="isActive(item.path) ? 'page' : undefined">
            <NavIcon :path="item.icon" />
            <span class="nav-link__label">{{ t(`nav.${item.key}`) }}</span>
          </NuxtLink>
        </li>
      </ul>
    </nav>
    <div v-if="drawerOpen" class="scrim" @click="drawerOpen = false" />

    <main id="main" class="content" tabindex="-1">
      <slot />
    </main>

    <nav class="bottom-nav" :aria-label="t('common.mainNavigation')">
      <NuxtLink v-for="item in primaryItems" :key="item.key" :to="item.path" class="bottom-nav__link" :aria-current="isActive(item.path) ? 'page' : undefined">
        <NavIcon :path="item.icon" />
        <span>{{ t(`nav.${item.key}`) }}</span>
      </NuxtLink>
      <button class="bottom-nav__link" type="button" data-testid="more-button" :aria-expanded="moreOpen" aria-controls="more-sheet" @click="moreOpen = !moreOpen">
        <NavIcon path="M5 12h.01M12 12h.01M19 12h.01" />
        <span>{{ t('common.more') }}</span>
      </button>
    </nav>

    <div v-if="moreOpen" class="sheet-scrim" data-testid="more-scrim" @click="moreOpen = false" />
    <div v-if="moreOpen" id="more-sheet" class="sheet" role="dialog" :aria-label="t('common.more')">
      <ul>
        <li v-for="item in moreItems" :key="item.key">
          <NuxtLink :to="item.path" class="nav-link">
            <NavIcon :path="item.icon" />
            <span>{{ t(`nav.${item.key}`) }}</span>
          </NuxtLink>
        </li>
      </ul>
    </div>
  </div>
</template>

<style scoped>
.shell { min-height: 100vh; min-height: 100dvh; }
.topbar {
  position: sticky;
  top: 0;
  z-index: 20;
  display: flex;
  align-items: center;
  gap: var(--space-3);
  padding: max(var(--space-3), env(safe-area-inset-top)) max(var(--space-4), env(safe-area-inset-right)) var(--space-3) max(var(--space-4), env(safe-area-inset-left));
  background: var(--surface);
  border-bottom: 1px solid var(--border);
}
.topbar__me { display: none; }
.topbar__menu { display: none; background: none; border: 0; color: var(--text); min-width: 44px; min-height: 44px; cursor: pointer; }
.topbar__bell { margin-left: auto; }
.topbar__tools { display: flex; gap: var(--space-2); }
.topbar:not(:has(.topbar__bell)) .topbar__tools { margin-left: auto; }
.brand { display: inline-flex; align-items: center; gap: var(--space-2); min-height: 44px; font-weight: 800; font-size: 1.35rem; letter-spacing: -0.01em; color: var(--text); text-decoration: none; }
.select {
  min-height: 40px;
  padding: 0 var(--space-3);
  border-radius: var(--radius-md);
  border: 1px solid var(--border);
  background: var(--surface-2);
  color: var(--text);
  font: inherit;
  cursor: pointer;
}
.sidebar ul, .sheet ul { list-style: none; margin: 0; padding: 0; display: grid; gap: var(--space-1); }
.nav-link, .bottom-nav__link {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-height: 44px;
  padding: 0 var(--space-3);
  color: var(--text-muted);
  text-decoration: none;
  border-radius: var(--radius-md);
  background: none;
  border: 0;
  font: inherit;
  cursor: pointer;
}
.nav-link[aria-current='page'], .bottom-nav__link[aria-current='page'] { color: var(--accent); background: var(--surface-2); font-weight: 700; }
.content { padding: var(--space-5) var(--space-4); max-width: 1100px; margin: 0 auto; outline: none; }
.bottom-nav, .sheet, .sheet-scrim { display: none; }

@media (min-width: 1024px) {
  .sidebar {
    position: fixed;
    top: 65px;
    bottom: 0;
    left: 0;
    width: var(--sidebar-width);
    padding: var(--space-4);
    background: var(--surface);
    border-right: 1px solid var(--border);
    overflow-y: auto;
  }
  .content, .topbar { margin-left: 0; }
  .content { margin-left: calc(var(--sidebar-width) + var(--space-5)); max-width: none; margin-right: var(--space-5); }
}

@media (min-width: 768px) and (max-width: 1023px) {
  .topbar__menu { display: inline-flex; align-items: center; justify-content: center; }
  .sidebar {
    position: fixed;
    top: 65px;
    bottom: 0;
    left: 0;
    width: var(--sidebar-width);
    padding: var(--space-4);
    background: var(--surface);
    border-right: 1px solid var(--border);
    transform: translateX(-100%);
    transition: transform 0.2s ease;
    z-index: 30;
  }
  .sidebar--open { transform: translateX(0); }
  .scrim { position: fixed; inset: 65px 0 0 0; background: rgb(10 6 18 / 50%); z-index: 25; }
}

@media (max-width: 767px) {
  .sidebar, .scrim, .topbar__tools { display: none; }
  .brand__name { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
  .topbar__me {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    width: 44px;
    height: 44px;
    border-radius: 50%;
    background: var(--accent);
    border: 0;
    color: var(--accent-contrast);
    font-weight: 700;
    font-size: 1.05rem;
    text-decoration: none;
  }
  .content { padding-bottom: calc(var(--bottom-nav-height) + env(safe-area-inset-bottom) + var(--space-5)); }
  .bottom-nav {
    position: fixed;
    inset: auto 0 0 0;
    height: calc(var(--bottom-nav-height) + env(safe-area-inset-bottom));
    padding-bottom: env(safe-area-inset-bottom);
    display: grid;
    grid-template-columns: repeat(5, 1fr);
    background: var(--surface);
    border-top: 1px solid var(--border);
    z-index: 20;
  }
  .bottom-nav__link { flex-direction: column; justify-content: center; gap: 2px; font-size: 0.72rem; padding: 0; }
  .sheet {
    display: block;
    position: fixed;
    inset: auto 0 calc(var(--bottom-nav-height) + env(safe-area-inset-bottom)) 0;
    padding: var(--space-4);
    overscroll-behavior: contain;
    background: var(--surface);
    border-top: 1px solid var(--border);
    border-radius: var(--radius-lg) var(--radius-lg) 0 0;
    max-height: 60vh;
    overflow-y: auto;
    z-index: 25;
  }
  .sheet-scrim {
    display: block;
    position: fixed;
    inset: 0;
    background: rgb(10 6 18 / 45%);
    z-index: 24;
  }
}
</style>
