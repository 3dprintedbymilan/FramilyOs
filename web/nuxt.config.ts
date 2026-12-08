export default defineNuxtConfig({
  compatibilityDate: '2025-07-15',
  devtools: { enabled: false },
  modules: ['@nuxtjs/i18n', '@vite-pwa/nuxt'],
  css: ['~/assets/css/tokens.css', '~/assets/css/base.css', '~/assets/css/couple.css', '~/assets/css/trips.css'],
  typescript: { strict: true },
  runtimeConfig: {
    apiTarget: 'http://localhost:8080',
    public: {
      contactEmail: '',
    },
  },
  i18n: {
    strategy: 'no_prefix',
    defaultLocale: 'en',
    locales: [
      { code: 'en', language: 'en-GB', name: 'English', file: 'en.json' },
      { code: 'nl', language: 'nl-BE', name: 'Nederlands', file: 'nl.json' },
    ],
    detectBrowserLanguage: {
      useCookie: true,
      cookieKey: 'framily_locale',
      fallbackLocale: 'en',
    },
  },
  app: {
    head: {
      htmlAttrs: { lang: 'en' },
      meta: [
        { name: 'theme-color', content: '#14101c' },
        { name: 'viewport', content: 'width=device-width, initial-scale=1, viewport-fit=cover' },
      ],
    },
  },
  pwa: {
    registerType: 'autoUpdate',
    manifest: {
      name: 'Framily',
      short_name: 'Framily',
      description: 'Your private space for friends, relationships and groups.',
      theme_color: '#14101c',
      background_color: '#14101c',
      display: 'standalone',
      start_url: '/',
      icons: [
        { src: '/icon-192.png', sizes: '192x192', type: 'image/png' },
        { src: '/icon-512.png', sizes: '512x512', type: 'image/png' },
        { src: '/icon-512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' },
      ],
    },
    strategies: 'buildSW',
    buildSW: { swSrc: 'service-worker/sw.ts' },
    devOptions: { enabled: false },
  },
})
