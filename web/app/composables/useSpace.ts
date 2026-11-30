import type { SpaceDetail } from '~/utils/spaces'

export function useSpace(id: string) {
  const api = useApi()
  const space = ref<SpaceDetail | null>(null)
  const loading = ref(true)
  const notFound = ref(false)
  const failed = ref(false)

  async function load() {
    loading.value = true
    notFound.value = false
    failed.value = false
    try {
      space.value = await api.get<SpaceDetail>(`/api/spaces/${encodeURIComponent(id)}`)
    }
    catch (caught) {
      if (toApiError(caught).status === 404) {
        notFound.value = true
      }
      else {
        failed.value = true
      }
    }
    finally {
      loading.value = false
    }
  }

  onMounted(() => {
    void load()
  })

  return { space, loading, notFound, failed, reload: load }
}
