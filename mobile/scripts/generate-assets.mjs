import { execFileSync } from 'node:child_process'
import { existsSync, mkdirSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import sharp from 'sharp'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const master = process.env.LOGO_MASTER || join(root, '..', 'web', 'public', 'icon-512.png')
const assets = join(root, 'assets')
const brand = { r: 0x14, g: 0x10, b: 0x1c, alpha: 1 }
const iconSize = 1024
const splashSize = 2732

if (!existsSync(master)) {
  throw new Error(`Logo master not found: ${master}`)
}
mkdirSync(assets, { recursive: true })

const source = sharp(master).ensureAlpha()
const meta = await source.metadata()
const raw = await sharp(master).ensureAlpha().raw().toBuffer()
const pixel = (x, y) => {
  const offset = (y * meta.width + x) * 4
  return `rgb(${raw[offset]},${raw[offset + 1]},${raw[offset + 2]})`
}
const from = pixel(2, 2)
const to = pixel(meta.width - 3, meta.height - 3)

const full = await sharp(master).removeAlpha().resize(iconSize, iconSize, { kernel: 'lanczos3' }).png().toBuffer()
await sharp(full).toFile(join(assets, 'icon-only.png'))

const gradient = `<svg xmlns="http://www.w3.org/2000/svg" width="${iconSize}" height="${iconSize}"><defs><linearGradient id="g" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="${from}"/><stop offset="1" stop-color="${to}"/></linearGradient></defs><rect width="100%" height="100%" fill="url(#g)"/></svg>`
await sharp(Buffer.from(gradient)).png().toFile(join(assets, 'icon-background.png'))

const { data, info } = await sharp(full).raw().toBuffer({ resolveWithObject: true })
const foreground = Buffer.alloc(info.width * info.height * 4)
for (let i = 0; i < info.width * info.height; i++) {
  const lightest = Math.min(data[i * info.channels], data[i * info.channels + 1], data[i * info.channels + 2])
  const alpha = Math.max(0, Math.min(255, Math.round(((lightest - 150) / 90) * 255)))
  foreground[i * 4] = 255
  foreground[i * 4 + 1] = 255
  foreground[i * 4 + 2] = 255
  foreground[i * 4 + 3] = alpha
}
await sharp(foreground, { raw: { width: info.width, height: info.height, channels: 4 } }).png().toFile(join(assets, 'icon-foreground.png'))

const logoSize = 720
const rounded = Buffer.from(`<svg xmlns="http://www.w3.org/2000/svg" width="${logoSize}" height="${logoSize}"><rect width="${logoSize}" height="${logoSize}" rx="${Math.round(logoSize * 0.22)}"/></svg>`)
const logo = await sharp(full).resize(logoSize, logoSize).composite([{ input: rounded, blend: 'dest-in' }]).png().toBuffer()
for (const name of ['splash.png', 'splash-dark.png']) {
  await sharp({ create: { width: splashSize, height: splashSize, channels: 4, background: brand } })
    .composite([{ input: logo, gravity: 'center' }])
    .png()
    .toFile(join(assets, name))
}

const bin = join(root, 'node_modules', '.bin', process.platform === 'win32' ? 'capacitor-assets.cmd' : 'capacitor-assets')
execFileSync(bin, ['generate', '--android', '--ios', '--iconBackgroundColor', '#14101c', '--iconBackgroundColorDark', '#14101c', '--splashBackgroundColor', '#14101c', '--splashBackgroundColorDark', '#14101c'], { cwd: root, stdio: 'inherit', shell: process.platform === 'win32' })
