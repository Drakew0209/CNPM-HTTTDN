import { defineConfig, devices } from '@playwright/test';

export default defineConfig({
  testDir: './e2e', testMatch: 'crm-surveys.spec.ts', workers: 1,
  use: { baseURL: 'http://127.0.0.1:5188', serviceWorkers: 'block', ...devices['Desktop Chrome'], trace: 'retain-on-failure' },
  webServer: { command: 'npm run dev -- --mode http --port 5188', wait: { stdout: /Local:.*5188/ }, timeout: 30000 },
});
