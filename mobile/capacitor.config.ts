import type { CapacitorConfig } from '@capacitor/cli'

const APP_ID = 'be.framily.app'
const APP_NAME = 'Framily'
const BRAND_COLOR = '#14101c'
const DEFAULT_SERVER_URL = 'https://ca-framily-web.greencliff-89b7e746.northeurope.azurecontainerapps.io'

const serverUrl = (process.env.CAPACITOR_SERVER_URL || DEFAULT_SERVER_URL).replace(/\/+$/, '')
const serverHost = new URL(serverUrl).host

const config: CapacitorConfig = {
  appId: APP_ID,
  appName: APP_NAME,
  webDir: 'www',
  backgroundColor: BRAND_COLOR,
  appendUserAgent: 'FramilyApp',
  server: {
    url: serverUrl,
    cleartext: false,
    allowNavigation: [serverHost],
    errorPath: 'index.html',
  },
  android: {
    allowMixedContent: false,
  },
  ios: {
    contentInset: 'never',
    backgroundColor: BRAND_COLOR,
  },
  plugins: {
    SplashScreen: {
      backgroundColor: BRAND_COLOR,
      launchShowDuration: 1200,
      launchFadeOutDuration: 300,
      showSpinner: false,
    },
    StatusBar: {
      backgroundColor: BRAND_COLOR,
      style: 'DARK',
      overlaysWebContent: false,
    },
  },
}

export default config
