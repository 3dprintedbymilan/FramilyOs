import { describe, expect, it } from 'vitest'
import { readExifDate, readExifDateFromFile } from '../../app/utils/exif'
import { jpegWithExifDate } from '../e2e/testImages'

describe('readExifDate', () => {
  it('reads DateTimeOriginal from little-endian EXIF', () => {
    const date = readExifDate(new Uint8Array(jpegWithExifDate('2021:07:04 15:30:05')))
    expect(date).toEqual(new Date(2021, 6, 4, 15, 30, 5))
  })

  it('reads DateTimeOriginal from big-endian EXIF', () => {
    const date = readExifDate(new Uint8Array(jpegWithExifDate('1999:12:31 23:59:59', 'MM')))
    expect(date).toEqual(new Date(1999, 11, 31, 23, 59, 59))
  })

  it('works on a view into a larger buffer', () => {
    const jpeg = jpegWithExifDate('2020:02:29 01:02:03')
    const padded = new Uint8Array(jpeg.length + 10)
    padded.set(jpeg, 5)
    expect(readExifDate(padded.subarray(5, 5 + jpeg.length))).toEqual(new Date(2020, 1, 29, 1, 2, 3))
  })

  it('returns null for non-JPEG data', () => {
    expect(readExifDate(new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0, 0, 0, 0]))).toBeNull()
    expect(readExifDate(new Uint8Array())).toBeNull()
  })

  it('returns null for a JPEG without EXIF', () => {
    expect(readExifDate(new Uint8Array([0xff, 0xd8, 0xff, 0xd9]))).toBeNull()
  })

  it('returns null for impossible or zero dates', () => {
    expect(readExifDate(new Uint8Array(jpegWithExifDate('0000:00:00 00:00:00')))).toBeNull()
    expect(readExifDate(new Uint8Array(jpegWithExifDate('2021:13:40 25:61:61')))).toBeNull()
    expect(readExifDate(new Uint8Array(jpegWithExifDate('not a date at all!')))).toBeNull()
  })

  it('does not throw on truncated data', () => {
    const jpeg = jpegWithExifDate('2021:07:04 15:30:05')
    for (let length = 0; length < jpeg.length; length += 7) {
      expect(() => readExifDate(new Uint8Array(jpeg.subarray(0, length)))).not.toThrow()
    }
    expect(readExifDate(new Uint8Array(jpeg.subarray(0, 40)))).toBeNull()
  })

  it('skips other segments before the EXIF one', () => {
    const exif = jpegWithExifDate('2018:08:08 08:08:08')
    const app0 = Buffer.from([0xff, 0xe0, 0x00, 0x06, 1, 2, 3, 4])
    const bytes = Buffer.concat([exif.subarray(0, 2), app0, exif.subarray(2)])
    expect(readExifDate(new Uint8Array(bytes))).toEqual(new Date(2018, 7, 8, 8, 8, 8))
  })
})

describe('readExifDateFromFile', () => {
  it('reads from a JPEG blob and ignores other types', async () => {
    const bytes = jpegWithExifDate('2021:07:04 15:30:05')
    const jpeg = new File([new Uint8Array(bytes)], 'a.jpg', { type: 'image/jpeg' })
    const png = new File([new Uint8Array(bytes)], 'a.png', { type: 'image/png' })
    expect(await readExifDateFromFile(jpeg)).toEqual(new Date(2021, 6, 4, 15, 30, 5))
    expect(await readExifDateFromFile(png)).toBeNull()
  })
})
