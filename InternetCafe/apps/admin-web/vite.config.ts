import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';
import { fileURLToPath, URL } from 'node:url';
import { rmSync } from 'node:fs';
import { resolve } from 'node:path';

export default defineConfig({
  plugins: [react(), {
    name: 'exclude-production-mock-worker',
    apply: 'build',
    writeBundle(options) { rmSync(resolve(options.dir || fileURLToPath(new URL('./dist', import.meta.url)), 'mockServiceWorker.js'), { force: true }); },
  }],
  resolve: { preserveSymlinks: true },
  server: { fs: { strict: true, allow: [fileURLToPath(new URL('.', import.meta.url)), fileURLToPath(new URL('../../mock', import.meta.url)), ...(process.env.VITEST ? [fileURLToPath(new URL('../../../testing/unit', import.meta.url))] : [])] } },
  test: { environment: 'node', include: ['src/**/*.test.{ts,tsx}', '../../mock/**/*.test.ts', '../../../testing/unit/**/*.test.ts'] },
  build: { sourcemap: false, minify: 'esbuild', chunkSizeWarningLimit: 1100 },
});
