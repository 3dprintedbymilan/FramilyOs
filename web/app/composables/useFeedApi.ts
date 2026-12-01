import type { Page, Post, PostComment, UpdateItem, UploadUrlResponse } from '~/utils/feed'

export type ReactionTarget = 'posts' | 'comments'

function pageQuery(cursor: string | null, limit?: number) {
  const params = new URLSearchParams()
  if (cursor) params.set('cursor', cursor)
  if (limit) params.set('limit', String(limit))
  const query = params.toString()
  return query ? `?${query}` : ''
}

export function useFeedApi(spaceId: string) {
  const api = useApi()
  const mediaUpload = useMediaUpload(spaceId)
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
    uploadImage: (file: File, contentType: string, onProgress: (fraction: number) => void) =>
      mediaUpload.upload(file, contentType, onProgress),
  }
}

export function useUpdatesApi() {
  const api = useApi()
  return {
    listUpdates: (cursor: string | null) => api.get<Page<UpdateItem>>(`/api/feed/updates${pageQuery(cursor)}`),
  }
}
