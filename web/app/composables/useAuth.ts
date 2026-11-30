export interface Profile {
  id: string
  email: string
  emailConfirmed: boolean
  displayName: string
  birthday: string | null
  locale: 'en' | 'nl'
  theme: 'system' | 'light' | 'dark'
  hasAvatar: boolean
  createdAt: string
}

export const publicPaths = ['/login', '/register', '/forgot-password', '/reset-password', '/confirm-email']

export function useAuth() {
  const api = useApi()
  const user = useState<Profile | null>('auth-user', () => null)
  const loaded = useState('auth-loaded', () => false)
  const nuxtApp = useNuxtApp()
  const preference = useThemePreference()

  function apply(profile: Profile) {
    user.value = profile
    preference.value = profile.theme
    void nuxtApp.$i18n.setLocale(profile.locale)
  }

  async function refresh() {
    try {
      apply(await api.get<Profile>('/api/accounts/me'))
    }
    catch {
      user.value = null
    }
    finally {
      loaded.value = true
    }
  }

  async function login(email: string, password: string) {
    await api.post('/api/accounts/login', { email, password })
    await refresh()
  }

  async function logout() {
    await api.post('/api/accounts/logout')
    user.value = null
    await navigateTo('/login')
  }

  return { user, loaded, apply, refresh, login, logout }
}
