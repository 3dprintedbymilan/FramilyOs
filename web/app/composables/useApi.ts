export interface ApiError {
  status: number
  code?: string
  message: string
  fields: Record<string, string>
}

interface FetchErrorShape {
  statusCode?: number
  data?: {
    code?: string
    detail?: string
    errors?: Record<string, string[]>
  }
}

export function toApiError(error: unknown): ApiError {
  const shape = (error ?? {}) as FetchErrorShape
  const fields: Record<string, string> = {}
  for (const [name, messages] of Object.entries(shape.data?.errors ?? {})) {
    const key = name.charAt(0).toLowerCase() + name.slice(1)
    fields[key] = messages[0] ?? ''
  }
  return {
    status: shape.statusCode ?? 0,
    code: shape.data?.code,
    message: shape.data?.detail ?? '',
    fields,
  }
}

export function useApi() {
  return {
    get: <T>(path: string) => $fetch<T>(path, { credentials: 'include' }),
    post: <T>(path: string, body?: Record<string, unknown>) =>
      $fetch<T>(path, { method: 'POST', body, credentials: 'include' }),
    put: <T>(path: string, body?: Record<string, unknown>) =>
      $fetch<T>(path, { method: 'PUT', body, credentials: 'include' }),
    del: <T>(path: string, body?: Record<string, unknown>) =>
      $fetch<T>(path, { method: 'DELETE', body, credentials: 'include' }),
  }
}
