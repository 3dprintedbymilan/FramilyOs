export const nativeAppAgentToken = 'FramilyApp'

export function isNativeApp(userAgent: string | undefined | null): boolean {
  return !!userAgent && userAgent.includes(nativeAppAgentToken)
}
