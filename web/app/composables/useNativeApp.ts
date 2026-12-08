export function useNativeApp() {
  const userAgent = import.meta.server ? useRequestHeaders(['user-agent'])['user-agent'] : navigator.userAgent
  return { isNative: isNativeApp(userAgent) }
}
