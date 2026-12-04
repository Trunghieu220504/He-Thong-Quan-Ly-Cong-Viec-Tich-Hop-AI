import { defineConfig, devices } from '@playwright/test'

export default defineConfig({
  testDir: './e2e',
  outputDir: 'test-results/e2e/test-results',
  timeout: 90_000,
  expect: { timeout: 45_000 },
  fullyParallel: false,
  reporter: [['list'], ['html', { outputFolder: 'test-results/e2e/report', open: 'never' }]],
  use: {
    baseURL: process.env.E2E_BASE_URL || 'http://localhost:3000',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
})
