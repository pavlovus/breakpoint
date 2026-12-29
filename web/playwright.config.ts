import { defineConfig } from '@playwright/test'

// Run through scripts/e2e.sh, which starts what the tests need and sets these variables.
const port = process.env.E2E_API_PORT ?? '5111'

export default defineConfig({
  testDir: './e2e',
  testMatch: '*.e2e.ts',
  // One story on one queue of runs; parallel tests would wait for each other's load.
  // Cleared at every start, so not the parent folder: e2e.sh writes its logs there.
  outputDir: 'test-results/browser',
  workers: 1,
  timeout: 180_000,
  expect: { timeout: 15_000 },
  forbidOnly: process.env.CI !== undefined,
  reporter: [['list'], ['junit', { outputFile: 'test-results/e2e.xml' }]],
  use: {
    baseURL: `http://localhost:${port}`,
    browserName: 'chromium',
    locale: 'en-GB',
    // Without it a missing control would use up the whole test's time.
    actionTimeout: 15_000,
    screenshot: 'only-on-failure',
    // No trace: it would store the share token and the passwords of the run in a published file.
    trace: 'off',
  },
})
