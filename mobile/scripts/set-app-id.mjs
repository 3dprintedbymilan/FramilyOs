import { readFileSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = join(dirname(fileURLToPath(import.meta.url)), '..')
const appId = process.argv[2]

if (!appId || !/^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$/.test(appId)) {
  console.error('Usage: npm run app-id -- com.example.app')
  process.exit(1)
}

const edits = [
  ['capacitor.config.ts', /const APP_ID = '[^']*'/, `const APP_ID = '${appId}'`],
  ['android/app/build.gradle', /applicationId "[^"]*"/, `applicationId "${appId}"`],
  ['ios/App/App.xcodeproj/project.pbxproj', /PRODUCT_BUNDLE_IDENTIFIER = [^;]*;/g, `PRODUCT_BUNDLE_IDENTIFIER = ${appId};`],
]

for (const [file, pattern, replacement] of edits) {
  const path = join(root, file)
  writeFileSync(path, readFileSync(path, 'utf8').replace(pattern, replacement))
  console.log(`Updated ${file}`)
}
