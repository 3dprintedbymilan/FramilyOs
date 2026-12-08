import { mkdirSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const defaultUrl = 'https://ca-framily-web.greencliff-89b7e746.northeurope.azurecontainerapps.io'
const serverUrl = (process.env.CAPACITOR_SERVER_URL || defaultUrl).replace(/\/+$/, '')

mkdirSync(join(root, 'www'), { recursive: true })
writeFileSync(join(root, 'www', 'server-config.js'), `window.FRAMILY_SERVER_URL = ${JSON.stringify(serverUrl)};\n`)
console.log(`Wrote www/server-config.js for ${new URL(serverUrl).origin}`)
