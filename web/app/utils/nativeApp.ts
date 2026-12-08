export const nativeAppAgentToken = 'FramilyApp'

export function isNativeApp(userAgent: string | undefined | null): boolean {
  return !!userAgent && userAgent.includes(nativeAppAgentToken)
}

export function externalHttpUrl(href: string | null | undefined, currentOrigin: string): string | null {
  if (!href) {
    return null
  }
  try {
    const url = new URL(href, currentOrigin)
    if ((url.protocol === 'http:' || url.protocol === 'https:') && url.origin !== currentOrigin) {
      return url.toString()
    }
  }
  catch {
    return null
  }
  return null
}
