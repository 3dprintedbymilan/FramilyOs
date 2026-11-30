const TAG_EXIF_POINTER = 0x8769
const TAG_DATE_TIME_ORIGINAL = 0x9003
const TYPE_ASCII = 2

function ascii(view: DataView, start: number, length: number): string {
  let out = ''
  for (let i = 0; i < length; i += 1) out += String.fromCharCode(view.getUint8(start + i))
  return out
}

function findEntry(view: DataView, tiff: number, ifdOffset: number, tag: number, little: boolean, end: number): number | null {
  const ifd = tiff + ifdOffset
  if (ifd + 2 > end) return null
  const count = view.getUint16(ifd, little)
  for (let i = 0; i < count; i += 1) {
    const entry = ifd + 2 + i * 12
    if (entry + 12 > end) return null
    if (view.getUint16(entry, little) === tag) return entry
  }
  return null
}

function parseDate(text: string): Date | null {
  const match = /^(\d{4}):(\d{2}):(\d{2})[ T](\d{2}):(\d{2}):(\d{2})/.exec(text)
  if (!match) return null
  const [year, month, day, hour, minute, second] = match.slice(1).map(Number) as [number, number, number, number, number, number]
  if (year < 1900 || month < 1 || month > 12 || day < 1 || day > 31 || hour > 23 || minute > 59 || second > 59) return null
  const date = new Date(year, month - 1, day, hour, minute, second)
  return Number.isNaN(date.getTime()) ? null : date
}

function readTiff(view: DataView, tiff: number, end: number): Date | null {
  if (tiff + 8 > end) return null
  const order = view.getUint16(tiff)
  const little = order === 0x4949
  if (!little && order !== 0x4d4d) return null
  if (view.getUint16(tiff + 2, little) !== 42) return null
  const pointerEntry = findEntry(view, tiff, view.getUint32(tiff + 4, little), TAG_EXIF_POINTER, little, end)
  if (pointerEntry === null) return null
  const dateEntry = findEntry(view, tiff, view.getUint32(pointerEntry + 8, little), TAG_DATE_TIME_ORIGINAL, little, end)
  if (dateEntry === null) return null
  if (view.getUint16(dateEntry + 2, little) !== TYPE_ASCII) return null
  const count = view.getUint32(dateEntry + 4, little)
  if (count < 19 || count > 64) return null
  const valueStart = count > 4 ? tiff + view.getUint32(dateEntry + 8, little) : dateEntry + 8
  if (valueStart + count > end) return null
  return parseDate(ascii(view, valueStart, count))
}

/** Reads EXIF DateTimeOriginal from the start of a JPEG. The result is a local-time Date (EXIF has no time zone). */
export function readExifDate(bytes: Uint8Array): Date | null {
  try {
    const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength)
    if (bytes.length < 4 || view.getUint16(0) !== 0xffd8) return null
    let offset = 2
    while (offset + 4 <= bytes.length) {
      if (view.getUint8(offset) !== 0xff) return null
      const marker = view.getUint8(offset + 1)
      if (marker === 0xff) {
        offset += 1
        continue
      }
      if (marker === 0xd8 || marker === 0x01 || (marker >= 0xd0 && marker <= 0xd7)) {
        offset += 2
        continue
      }
      if (marker === 0xda || marker === 0xd9) return null
      const length = view.getUint16(offset + 2)
      if (length < 2) return null
      if (marker === 0xe1) {
        const start = offset + 4
        const segmentEnd = Math.min(bytes.length, offset + 2 + length)
        if (start + 6 <= segmentEnd && ascii(view, start, 4) === 'Exif' && view.getUint8(start + 4) === 0 && view.getUint8(start + 5) === 0) {
          const found = readTiff(view, start + 6, segmentEnd)
          if (found) return found
        }
      }
      offset += 2 + length
    }
    return null
  }
  catch {
    return null
  }
}

export async function readExifDateFromFile(file: Blob & { type: string }): Promise<Date | null> {
  if (file.type !== 'image/jpeg') return null
  try {
    const head = await file.slice(0, 262_144).arrayBuffer()
    return readExifDate(new Uint8Array(head))
  }
  catch {
    return null
  }
}
