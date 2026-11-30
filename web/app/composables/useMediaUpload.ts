import type { UploadUrlResponse } from '~/utils/feed'

export type UploadPurpose = 'post' | 'memory' | 'memory-thumbnail'

export function putFile(
  url: string,
  file: Blob,
  contentType: string,
  headers: Record<string, string>,
  onProgress: (fraction: number) => void,
  signal?: AbortSignal,
): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal?.aborted) {
      reject(new Error('upload aborted'))
      return
    }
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
    signal?.addEventListener('abort', () => request.abort(), { once: true })
    request.send(file)
  })
}

export function useMediaUpload(spaceId: string) {
  const api = useApi()
  const base = `/api/spaces/${encodeURIComponent(spaceId)}`

  async function upload(
    file: Blob,
    contentType: string,
    onProgress: (fraction: number) => void,
    options: { purpose?: UploadPurpose, signal?: AbortSignal } = {},
  ): Promise<string> {
    const purpose = options.purpose ?? 'post'
    const body: Record<string, unknown> = { contentType, sizeBytes: file.size }
    if (purpose !== 'post') body.purpose = purpose
    const target = await api.post<UploadUrlResponse>(`${base}/media/upload-url`, body)
    await putFile(target.url, file, contentType, target.headers ?? {}, onProgress, options.signal)
    return target.key
  }

  return { upload }
}
