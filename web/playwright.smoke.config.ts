import { defineConfig, devices } from '@playwright/test'

// Real-stack smoke tests: browser -> Nuxt proxy -> ASP.NET API -> PostgreSQL + S3 storage.
// Start the stack first (docker compose -f ../docker-compose.ci.yml up --build --wait); nothing is mocked here.
const baseURL = process.env.SMOKE_BASE_URL ?? 'http://localhost:3000'
const storageHost = process.env.SMOKE_STORAGE_HOST ?? 's3mock'

const use = {
  baseURL,
  ignoreHTTPSErrors: true, // S3Mock serves presigned URLs over its self-signed TLS port
  trace: 'on-first-retry' as const,
  screenshot: 'only-on-failure' as const,
  launchOptions: { args: [`--host-resolver-rules=MAP ${storageHost} 127.0.0.1`] },
}

export default defineConfig({
  testDir: 'tests/smoke',
  outputDir: 'test-results/smoke',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  workers: process.env.CI ? 2 : undefined,
  timeout: 60_000,
  expect: { timeout: 15_000 },
  reporter: process.env.CI ? [['github'], ['list']] : 'list',
  projects: [
    { name: 'desktop', use: { ...devices['Desktop Chrome'], ...use } },
    { name: 'mobile', use: { ...devices['Pixel 7'], ...use } },
  ],
})
