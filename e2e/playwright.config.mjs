import { defineConfig, devices } from '@playwright/test';

// Runs against an already running server (Development, demo seed, fresh database, Seed:DemoPassword set):
//   BASE=http://127.0.0.1:5081 DEMO_PASSWORD=... npx playwright test
// The tests change data (marks, withdrawals, new students), so use a throw-away database. They run one at a time.
export default defineConfig({
  testDir: './tests',
  globalSetup: './global-setup.mjs',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  forbidOnly: !!process.env.CI,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: process.env.BASE ?? 'http://127.0.0.1:5081',
    trace: 'retain-on-failure',
    ...devices['Desktop Chrome'],
    viewport: { width: 1280, height: 900 },
  },
});
