export interface PushPayload {
  title: string
  body: string
  url: string
  tag: string | undefined
  type: string | undefined
}

export function sameOriginPath(raw: unknown, origin: string): string {
  if (typeof raw !== 'string' || !raw) return '/'
  try {
    const target = new URL(raw, origin)
    if (target.origin !== origin) return '/'
    return `${target.pathname}${target.search}${target.hash}`
  }
  catch {
    return '/'
  }
}

export function parsePushPayload(raw: unknown, origin: string): PushPayload {
  const data = raw && typeof raw === 'object' ? raw as Record<string, unknown> : {}
  const text = (value: unknown) => (typeof value === 'string' ? value : '')
  return {
    title: text(data.title) || 'Framily',
    body: text(data.body),
    url: sameOriginPath(data.url, origin),
    tag: text(data.tag) || undefined,
    type: text(data.type) || undefined,
  }
}
