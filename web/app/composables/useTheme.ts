export type ThemePreference = 'system' | 'light' | 'dark'

export function useThemePreference() {
  return useCookie<ThemePreference>('framily_theme', {
    default: () => 'system',
    maxAge: 60 * 60 * 24 * 365,
    sameSite: 'lax',
  })
}

export function useTheme() {
  const preference = useThemePreference()

  useHead({
    htmlAttrs: {
      'data-theme': computed(() => (preference.value === 'system' ? undefined : preference.value)),
    },
  })

  function cycle() {
    const order: ThemePreference[] = ['system', 'light', 'dark']
    preference.value = order[(order.indexOf(preference.value) + 1) % order.length]!
  }

  return { preference, cycle }
}
