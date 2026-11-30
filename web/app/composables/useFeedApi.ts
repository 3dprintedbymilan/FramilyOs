import type { Page, Post, PostComment, UpdateItem, UploadUrlResponse } from '~/utils/feed'

export type ReactionTarget = 'posts' | 'comments'

function pageQuery(cursor: string | null, limit?: number) {
  const params = new URLSearchParams()
  if (cursor) params.set('cursor', cursor)
  if (limit) params.set('limit', String(limit))
  const query = params.toString()
  return query ? `?${query}` : ''
}

export function putFile(
  url: string,
  file: Blob,
  contentType: string,
  headers: Record<string, string>,
  onProgress: (fraction: number) => void,
): Promise<void> {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest()
    request.open('PUT', url)
    for (const [name, value] of Object.entries(headers)) request.setRequestHeader(name, value)
    request.setRequestHeader('Content-Type', contentType)
    request.upload.onprogress = (event) => {
      if (event.lengthComputable) onProgress(event.loaded / event.total)
    }
    request.onload = () => {
      if (request.status >= 200 && request.status < 300) {
        onProgress(1)
        resolve()
      }
      else {
        reject(new Error(`upload failed with status ${request.status}`))
      }
    }
    request.onerror = () => reject(new Error('upload failed'))
    request.onabort = () => reject(new Error('upload aborted'))
    request.send(file)
  })
}

export function useFeedApi(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}`
  const feed = `${base}/feed`

  return {
    listPosts: (cursor: string | null) => api.get<Page<Post>>(`${feed}/posts${pageQuery(cursor)}`),
    createPost: (text: string, imageKeys: string[]) =>
      api.post<Post>(`${feed}/posts`, { text, imageKeys }),
    updatePost: (postId: string, text: string) =>
      api.put<Post>(`${feed}/posts/${encodeURIComponent(postId)}`, { text }),
    deletePost: (postId: string) => api.del<void>(`${feed}/posts/${encodeURIComponent(postId)}`),
    listComments: (postId: string, cursor: string | null) =>
      api.get<Page<PostComment>>(`${feed}/posts/${encodeURIComponent(postId)}/comments${pageQuery(cursor)}`),
    createComment: (postId: string, text: string) =>
      api.post<PostComment>(`${feed}/posts/${encodeURIComponent(postId)}/comments`, { text }),
    updateComment: (commentId: string, text: string) =>
      api.put<PostComment>(`${feed}/comments/${encodeURIComponent(commentId)}`, { text }),
    deleteComment: (commentId: string) => api.del<void>(`${feed}/comments/${encodeURIComponent(commentId)}`),
    setReaction: (target: ReactionTarget, id: string, emoji: string, on: boolean) => {
      const path = `${feed}/${target}/${encodeURIComponent(id)}/reactions/${encodeURIComponent(emoji)}`
      return on ? api.put<void>(path) : api.del<void>(path)
    },
    requestUpload: (contentType: string, sizeBytes: number) =>
      api.post<UploadUrlResponse>(`${base}/media/upload-url`, { contentType, sizeBytes }),
    uploadImage: async (file: File, contentType: string, onProgress: (fraction: number) => void) => {
      const target = await api.post<UploadUrlResponse>(`${base}/media/upload-url`, { contentType, sizeBytes: file.size })
      await putFile(target.url, file, contentType, target.headers ?? {}, onProgress)
      return target.key
    },
  }
}

export function useUpdatesApi() {
  const api = useApi()
  return {
    listUpdates: (cursor: string | null) => api.get<Page<UpdateItem>>(`/api/feed/updates${pageQuery(cursor)}`),
  }
}
