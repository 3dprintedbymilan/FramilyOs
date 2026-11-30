import type { Page } from '~/utils/feed'

export function usePagedList<T>(fetchPage: (cursor: string | null) => Promise<Page<T>>, keyOf: (item: T) => string) {
  const items = ref<T[]>([]) as Ref<T[]>
  const nextCursor = ref<string | null>(null)
  const loading = ref(true)
  const loadingMore = ref(false)
  const failed = ref(false)
  const moreFailed = ref(false)
  const hasMore = computed(() => nextCursor.value !== null)

  async function load() {
    loading.value = true
    failed.value = false
    moreFailed.value = false
    try {
      const page = await fetchPage(null)
      items.value = mergePage([], page.items, keyOf)
      nextCursor.value = page.nextCursor
    }
    catch {
      failed.value = true
    }
    finally {
      loading.value = false
    }
  }

  async function loadMore() {
    if (loadingMore.value || loading.value || nextCursor.value === null) return
    loadingMore.value = true
    moreFailed.value = false
    try {
      const page = await fetchPage(nextCursor.value)
      items.value = mergePage(items.value, page.items, keyOf)
      nextCursor.value = page.nextCursor
    }
    catch {
      moreFailed.value = true
    }
    finally {
      loadingMore.value = false
    }
  }

  function prepend(item: T) {
    items.value = mergePage([item], items.value, keyOf)
  }

  function append(item: T) {
    items.value = mergePage(items.value, [item], keyOf)
  }

  function replace(item: T) {
    const key = keyOf(item)
    items.value = items.value.map((existing) => (keyOf(existing) === key ? item : existing))
  }

  function remove(key: string) {
    items.value = items.value.filter((existing) => keyOf(existing) !== key)
  }

  return { items, loading, loadingMore, failed, moreFailed, hasMore, load, loadMore, prepend, append, replace, remove }
}
