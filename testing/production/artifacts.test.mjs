import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { resolve, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

// CAFE_WEB_ROOT also checks the actual published wwwroot, not only Vite dist.
const root = resolve(process.env.CAFE_WEB_ROOT || fileURLToPath(new URL('../../InternetCafe/apps/admin-web/dist', import.meta.url)));
const walk = dir => readdirSync(dir).flatMap(name => {
  const path = resolve(dir, name); return statSync(path).isDirectory() ? walk(path) : [path];
});
const files = walk(root);
const names = files.map(file => relative(root, file).replaceAll('\\', '/'));

test('production contains built HTML and bundled JavaScript', () => {
  const html = readFileSync(resolve(root, 'index.html'), 'utf8');
  assert.match(html, /\/assets\/[^"']+\.js/);
  assert.doesNotMatch(html, /\/src\/|@vite\/client|@react-refresh/);
  assert.ok(names.some(name => /^assets\/.+\.js$/.test(name)));
});
test('production publishes no TypeScript, source maps, mock worker or private project files', () => {
  for (const name of names) assert.doesNotMatch(name, /(?:\.map$|\.tsx?$|\.cs$|\.csproj$|\.pdb$|\.env(?:\.|$)|appsettings|mockServiceWorker|(?:^|\/)(?:src|mock|node_modules|\.git)\/)/i, name);
});
test('browser bundles contain no mock engine, seed credentials or embedded source maps', () => {
  for (const file of files.filter(file => /\.(?:js|css|html)$/.test(file))) {
    assert.doesNotMatch(readFileSync(file, 'utf8'), /Demo@123|createMockEngine|MOCK_INTERNAL_ERROR|mockServiceWorker|sourceMappingURL=|sourcesContent|BEGIN (?:RSA |EC )?PRIVATE KEY/, relative(root, file));
  }
});
