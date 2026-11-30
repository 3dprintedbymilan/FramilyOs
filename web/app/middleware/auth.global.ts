export default defineNuxtRouteMiddleware(async (to) => {
  if (import.meta.server) {
    return
  }

  const { user, loaded, refresh } = useAuth()
  if (!loaded.value) {
    await refresh()
  }

  const isPublic = publicPaths.includes(to.path)
  if (!user.value && !isPublic) {
    return navigateTo({ path: '/login', query: to.fullPath === '/' ? {} : { redirect: to.fullPath } })
  }

  if (user.value && (to.path === '/login' || to.path === '/register')) {
    return navigateTo('/')
  }
})
