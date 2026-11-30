export function useApi() {
  const config = useRuntimeConfig()
  const base = config.public.apiBase as string

  return {
    get: <T>(path: string) => $fetch<T>(`${base}${path}`, { credentials: 'include' }),
    post: <T>(path: string, body?: Record<string, unknown>) =>
      $fetch<T>(`${base}${path}`, { method: 'POST', body, credentials: 'include' }),
  }
}
