import { defineConfig } from '@playwright/test';

// `make e2e` starts a copy of the system for these tests and says where it is. There is no default address on purpose:
// the tests write payments and corrections, which do not belong in a system someone is using.
const baseURL = process.env.PSE_URL;
if (!baseURL) throw new Error('PSE_URL is not set. Run the browser tests with "make e2e" or "scripts\\pse.ps1 e2e".');

export default defineConfig({
  testDir: '.',
  timeout: 45_000,
  expect: { timeout: 12_000 },
  workers: 3,
  fullyParallel: true,
  reporter: [['list']],
  use: {
    baseURL,
    channel: process.env.PSE_BROWSER || undefined, // msedge or chrome uses an installed browser
    viewport: { width: 1360, height: 860 },
    locale: 'en-US', timezoneId: 'UTC', // in Thailand, or with a Thai browser, the console starts in Thai: see shop.spec.ts
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
  },
});
