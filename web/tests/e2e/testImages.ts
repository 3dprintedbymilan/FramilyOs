import { deflateSync } from 'node:zlib'

const crcTable = (() => {
  const table: number[] = []
  for (let n = 0; n < 256; n += 1) {
    let c = n
    for (let k = 0; k < 8; k += 1) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1
    table.push(c >>> 0)
  }
  return table
})()

function crc32(buffer: Buffer): number {
  let crc = 0xffffffff
  for (const byte of buffer) crc = crcTable[(crc ^ byte) & 0xff]! ^ (crc >>> 8)
  return (crc ^ 0xffffffff) >>> 0
}

function chunk(type: string, data: Buffer): Buffer {
  const length = Buffer.alloc(4)
  length.writeUInt32BE(data.length)
  const body = Buffer.concat([Buffer.from(type, 'ascii'), data])
  const crc = Buffer.alloc(4)
  crc.writeUInt32BE(crc32(body))
  return Buffer.concat([length, body, crc])
}

const pngCache = new Map<string, Buffer>()

/** A solid-colour PNG with the given pixel size. */
export function makePng(width: number, height: number, rgb: [number, number, number] = [109, 63, 214]): Buffer {
  const cacheKey = `${width}x${height}:${rgb.join(',')}`
  const cached = pngCache.get(cacheKey)
  if (cached) return cached
  const header = Buffer.alloc(13)
  header.writeUInt32BE(width, 0)
  header.writeUInt32BE(height, 4)
  header[8] = 8
  header[9] = 2
  const row = Buffer.alloc(1 + width * 3)
  for (let x = 0; x < width; x += 1) {
    row[1 + x * 3] = rgb[0]
    row[2 + x * 3] = rgb[1]
    row[3 + x * 3] = rgb[2]
  }
  const raw = Buffer.concat(Array.from({ length: height }, () => row))
  const png = Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header),
    chunk('IDAT', deflateSync(raw)),
    chunk('IEND', Buffer.alloc(0)),
  ])
  pngCache.set(cacheKey, png)
  return png
}

/** A tiny JPEG skeleton (SOI, APP1 with EXIF DateTimeOriginal, EOI). Not decodable, which is fine for reader tests. */
export function jpegWithExifDate(dateText: string, byteOrder: 'II' | 'MM' = 'II'): Buffer {
  const little = byteOrder === 'II'
  const u16 = (value: number) => {
    const b = Buffer.alloc(2)
    if (little) b.writeUInt16LE(value)
    else b.writeUInt16BE(value)
    return b
  }
  const u32 = (value: number) => {
    const b = Buffer.alloc(4)
    if (little) b.writeUInt32LE(value)
    else b.writeUInt32BE(value)
    return b
  }
  const text = Buffer.concat([Buffer.from(dateText, 'ascii'), Buffer.from([0])])
  const exifIfdOffset = 8 + 2 + 12 + 4
  const textOffset = exifIfdOffset + 2 + 12 + 4
  const tiff = Buffer.concat([
    Buffer.from(byteOrder, 'ascii'), u16(42), u32(8),
    u16(1), u16(0x8769), u16(4), u32(1), u32(exifIfdOffset), u32(0),
    u16(1), u16(0x9003), u16(2), u32(text.length), u32(textOffset), u32(0),
    text,
  ])
  const exif = Buffer.concat([Buffer.from('Exif\0\0', 'binary'), tiff])
  const length = Buffer.alloc(2)
  length.writeUInt16BE(exif.length + 2)
  return Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xe1]), length, exif, Buffer.from([0xff, 0xd9])])
}
