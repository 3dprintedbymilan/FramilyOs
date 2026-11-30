export const publicPaths = ['/login', '/register', '/forgot-password', '/reset-password', '/confirm-email']

export function isPublicPath(path: string): boolean {
  return publicPaths.includes(path) || /^\/join\/[^/]+\/?$/.test(path)
}
