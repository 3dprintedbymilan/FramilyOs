export function useDateLocale() {
  const { localeProperties } = useI18n()
  return computed(() => localeProperties.value.language ?? 'en-GB')
}
