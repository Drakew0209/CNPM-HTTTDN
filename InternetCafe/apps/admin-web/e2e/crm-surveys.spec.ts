import { test, expect } from '@playwright/test';
import { createMockEngine } from '../../../mock/engine';

test.beforeEach(async ({ page }) => {
  const engine = createMockEngine();
  const session = engine.handle('POST', '/api/v1/auth/login', { username: 'manager', password: 'Demo@123' }).body.data;
  await page.route('**/api/v1/**', async route => {
    const request = route.request();
    const result = engine.handle(request.method(), new URL(request.url()).pathname + new URL(request.url()).search,
      request.postData() ? request.postDataJSON() : undefined, request.headers().authorization?.replace('Bearer ', ''));
    await route.fulfill({ status: result.status, contentType: 'application/json', body: JSON.stringify(result.body) });
  });
  await page.addInitScript(value => localStorage.setItem('internetcafe.session', JSON.stringify(value)), session);
});

test('reopens a closed survey and deletes it only after confirmation', async ({ page }) => {
  await page.goto('/management/surveys');
  const row = page.getByRole('row').filter({ hasText: 'Trải nghiệm tại InternetCafe' });
  await row.getByRole('button', { name: 'Đóng', exact: true }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Xác nhận', exact: true }).click();
  await expect(row.getByText('Đã đóng', { exact: true })).toBeVisible();
  await row.getByRole('button', { name: 'Phát hành lại', exact: true }).click();
  const publish = page.getByRole('dialog');
  await expect(publish.getByText('Giữ nguyên kết quả và người nhận cũ')).toBeVisible();
  await publish.getByRole('button', { name: 'Phát hành khảo sát', exact: true }).click();
  await expect(row.getByText('Đang phát hành', { exact: true })).toBeVisible();
  await row.getByRole('button', { name: 'Xóa khảo sát Trải nghiệm tại InternetCafe', exact: true }).click();
  await expect(page.getByRole('dialog')).toContainText('toàn bộ câu trả lời sẽ bị xóa vĩnh viễn');
  await page.getByRole('dialog').getByRole('button', { name: 'Hủy', exact: true }).click();
  await expect(row).toBeVisible();
  await row.getByRole('button', { name: 'Xóa khảo sát Trải nghiệm tại InternetCafe', exact: true }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Xóa khảo sát', exact: true }).click();
  await expect(row).toHaveCount(0);
});

test('shows age proportions and switches survey result tables including no responses', async ({ page }) => {
  await page.goto('/management/customers');
  await expect(page.getByRole('region', { name: 'Thống kê khách hàng CRM' })).toHaveCount(0);
  await page.getByRole('menuitem', { name: 'Thống kê về khách hàng' }).click();
  await expect(page).toHaveURL(/customer-statistics$/);
  const statistics = page.getByRole('region', { name: 'Thống kê khách hàng CRM' });
  await expect(statistics.getByText('Tỷ lệ độ tuổi khách hàng', { exact: true })).toBeVisible();
  await expect(statistics.getByRole('cell', { name: 'Chưa xác định', exact: true })).toBeVisible();
  await expect(statistics.getByText('1 / 3 khách đã trả lời')).toBeVisible();
  await expect(statistics.getByRole('cell', { name: 'Rất hài lòng', exact: true })).toBeVisible();
  await page.getByRole('combobox', { name: 'Chọn khảo sát thống kê' }).click();
  await page.locator('.ant-select-item-option').filter({ hasText: 'Khảo sát thực đơn tháng mới' }).click();
  await expect(statistics.getByText('Chưa có phản hồi cho khảo sát này.')).toBeVisible();
  await expect(statistics.getByRole('cell', { name: 'Bánh mì', exact: true })).toBeVisible();
  await page.screenshot({ path: 'test-results/crm-statistics.png', fullPage: true });
});

test('creates and edits a survey with individual answer fields', async ({ page }) => {
  await page.goto('/management/surveys');
  await page.getByRole('button', { name: /Thêm khảo sát/ }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Tiêu đề', { exact: true }).fill('Khảo sát từng đáp án');
  await dialog.getByRole('textbox', { name: 'Câu 1 - Đáp án 1', exact: true }).fill('Rất hài lòng');
  await dialog.getByRole('button', { name: 'Thêm đáp án cho câu 1' }).click();
  await dialog.getByRole('textbox', { name: 'Câu 1 - Đáp án 2', exact: true }).fill('Rất hài lòng');
  await dialog.getByRole('button', { name: 'Lưu thông tin', exact: true }).click();
  await expect(dialog.getByText('Các đáp án phải khác nhau.')).toBeVisible();
  await dialog.getByRole('textbox', { name: 'Câu 1 - Đáp án 2', exact: true }).fill('Cần cải thiện');
  await dialog.getByRole('button', { name: 'Lưu thông tin', exact: true }).click();
  await expect(dialog).toBeHidden();
  const row = page.getByRole('row').filter({ hasText: 'Khảo sát từng đáp án' });
  await row.getByRole('button', { name: /^Sửa / }).click();
  await expect(dialog.getByRole('textbox', { name: 'Câu 1 - Đáp án 1', exact: true })).toHaveValue('Rất hài lòng');
  await expect(dialog.getByRole('textbox', { name: 'Câu 1 - Đáp án 2', exact: true })).toHaveValue('Cần cải thiện');
});
