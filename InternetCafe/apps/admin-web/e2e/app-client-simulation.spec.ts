import { test, expect, type Page } from '@playwright/test';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

// These checks share the browser MSW engine. SQL/desktop transport is tested in testing/backend.
async function call(page: Page, method: string, endpoint: string, body?: unknown, token?: string) {
  return page.evaluate(async ({ method, endpoint, body, token }) => {
    const response = await fetch(`/api/v1${endpoint}`, { method, headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) }, ...(body === undefined ? {} : { body: JSON.stringify(body) }) });
    return { status: response.status, body: await response.json() };
  }, { method, endpoint, body, token });
}
async function cashier(page: Page) {
  await page.goto('/login');
  await page.getByRole('button', { name: 'Thu ngân', exact: true }).click();
  await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click();
  await expect(page).toHaveURL(/\/management\/overview/);
}
async function customer(page: Page) {
  const response = await call(page, 'POST', '/auth/login', { username: 'gamer', password: 'Demo@123' });
  expect(response.status).toBe(200); return response.body.data.accessToken as string;
}

test('TC-APP-01: ClickOnce distribution portal has an install link', async ({ page }) => {
  await page.goto(pathToFileURL(path.resolve(process.cwd(), '../../../docs/client/index.html')).href);
  await expect(page).toHaveTitle(/InternetCafe|Cài đặt/i);
  await expect(page.locator('a, button').filter({ hasText: /Cài đặt|Install|Launch/i }).first()).toBeVisible();
});

test('TC-APP-02: Invalid station session request cannot appear as a successful lifecycle', async ({ page }) => {
  await cashier(page);
  const token = await customer(page);
  const result = await call(page, 'POST', '/sessions/start', { computerId: 'missing-machine' }, token);
  expect(result.status).toBe(404);
  expect(result.body.error.code).toBe('NOT_FOUND');
});

test('TC-APP-03: Customer session is shown on the operator grid and ending frees the machine', async ({ page }) => {
  await cashier(page); const token = await customer(page);
  const started = await call(page, 'POST', '/sessions/start', { computerId: 'pc-01' }, token);
  expect(started.status).toBe(201); expect(started.body.data.id).toBeTruthy();
  await page.locator('.side-menu').getByText('Phòng máy', { exact: true }).click();
  const card = page.locator('.machine-card').filter({ has: page.locator('.machine-name', { hasText: /01$/ }) });
  await expect(card).toContainText('Đang sử dụng', { timeout: 10000 });
  const ended = await call(page, 'POST', `/sessions/${started.body.data.id}/end`, {}, token);
  expect(ended.status).toBe(200);
  await expect(card).toContainText('Sẵn sàng', { timeout: 10000 });
});

test('TC-APP-04: Newly created customer order is present by ID in the operator queue', async ({ page }) => {
  await cashier(page); const token = await customer(page);
  const started = await call(page, 'POST', '/sessions/start', { computerId: 'pc-01' }, token);
  expect(started.status).toBe(201);
  try {
    const order = await call(page, 'POST', '/orders', { computerId: 'pc-01', items: [{ productId: 'p-001', quantity: 1 }], note: 'Browser simulator E2E' }, token);
    expect(order.status).toBe(201); expect(order.body.data.total).toBe(20000);
    await page.locator('.side-menu').getByText('Đơn dịch vụ', { exact: true }).click();
    await expect(page.locator(`.ant-table-tbody tr[data-row-key="${order.body.data.id}"]`)).toBeVisible({ timeout: 10000 });
    expect((await call(page, 'POST', `/orders/${order.body.data.id}/transition`, { status: 'Cancelled' }, token)).status).toBe(200);
  } finally {
    expect((await call(page, 'POST', `/sessions/${started.body.data.id}/end`, {}, token)).status).toBe(200);
  }
});
