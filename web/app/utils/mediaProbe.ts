import { maxThumbnailBytes, maxThumbnailEdge, validDimension } from './memories'
import type { MediaKind } from './memories'

export interface MediaProbe {
  thumbnail: Blob | null
  width: number | null
  height: number | null
  durationSeconds: number | null
}

const empty: MediaProbe = { thumbnail: null, width: null, height: null, durationSeconds: null }

function scaledCanvas(source: CanvasImageSource, width: number, height: number): HTMLCanvasElement {
  const scale = Math.min(1, maxThumbnailEdge / Math.max(width, height))
  const canvas = document.createElement('canvas')
  canvas.width = Math.max(1, Math.round(width * scale))
  canvas.height = Math.max(1, Math.round(height * scale))
  const context = canvas.getContext('2d')
  if (!context) throw new Error('no canvas context')
  context.drawImage(source, 0, 0, canvas.width, canvas.height)
  return canvas
}

function toJpeg(canvas: HTMLCanvasElement): Promise<Blob | null> {
  return new Promise((resolve) => {
    canvas.toBlob((blob) => resolve(blob && blob.size > 0 && blob.size <= maxThumbnailBytes ? blob : null), 'image/jpeg', 0.8)
  })
}

async function probeImage(file: Blob): Promise<MediaProbe> {
  const bitmap = await createImageBitmap(file)
  try {
    const thumbnail = await toJpeg(scaledCanvas(bitmap, bitmap.width, bitmap.height))
    return { thumbnail, width: validDimension(bitmap.width), height: validDimension(bitmap.height), durationSeconds: null }
  }
  finally {
    bitmap.close()
  }
}

function waitFor(target: HTMLVideoElement, event: string, ms: number): Promise<void> {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(`video ${event} timed out`)), ms)
    target.addEventListener(event, () => {
      clearTimeout(timer)
      resolve()
    }, { once: true })
    target.addEventListener('error', () => {
      clearTimeout(timer)
      reject(new Error('video error'))
    }, { once: true })
  })
}

async function probeVideo(file: Blob): Promise<MediaProbe> {
  const url = URL.createObjectURL(file)
  const video = document.createElement('video')
  try {
    video.muted = true
    video.playsInline = true
    video.preload = 'auto'
    video.src = url
    await waitFor(video, 'loadeddata', 8000)
    const duration = Number.isFinite(video.duration) ? video.duration : null
    const target = duration ? Math.min(1, duration / 2) : 0
    if (target > 0) {
      const seeked = waitFor(video, 'seeked', 5000)
      video.currentTime = target
      await seeked
    }
    const width = video.videoWidth
    const height = video.videoHeight
    const thumbnail = width > 0 && height > 0 ? await toJpeg(scaledCanvas(video, width, height)) : null
    return {
      thumbnail,
      width: validDimension(width),
      height: validDimension(height),
      durationSeconds: duration === null ? null : Math.min(86_400, Math.max(0, Math.round(duration))),
    }
  }
  finally {
    video.removeAttribute('src')
    video.load()
    URL.revokeObjectURL(url)
  }
}

/** Reads dimensions and builds a thumbnail in the browser. Never throws: failures simply yield no data. */
export async function probeMedia(file: Blob, kind: MediaKind): Promise<MediaProbe> {
  try {
    return kind === 'Video' ? await probeVideo(file) : await probeImage(file)
  }
  catch {
    return { ...empty }
  }
}
