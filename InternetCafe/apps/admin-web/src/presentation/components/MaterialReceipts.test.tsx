// @vitest-environment jsdom
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { App } from 'antd';
import { MaterialReceipts } from './MaterialReceipts';
vi.setConfig({ testTimeout: 30000 });

const { request, refresh } = vi.hoisted(() => ({ request: vi.fn(), refresh: vi.fn(async () => {}) }));
vi.mock('../../data-access/api', () => ({ api: request }));
vi.mock('./components', () => ({ useCafe: () => ({ refresh, session: { user: { fullName: 'Manager' } }, workspace: {
  suppliers: [{ id: 'supplier-001', name: 'Supplier A', active: true }], materials: [
    { id: 'mat-001', code: 'MAT-MI', name: 'Mì gói', unit: 'gói', unitCost: 4500, status: 'Active' },
    { id: 'mat-002', code: 'MAT-TRUNG', name: 'Trứng gà', unit: 'quả', unitCost: 3000, status: 'Active' },
  ],
} }) }));
beforeAll(() => {
  window.matchMedia = vi.fn().mockImplementation(query => ({ matches: false, media: query, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {}, dispatchEvent() { return false; } }));
  globalThis.ResizeObserver = class { observe() {} unobserve() {} disconnect() {} };
});
afterEach(() => { cleanup(); vi.clearAllMocks(); });
async function choose(label: string, option: string) {
  fireEvent.mouseDown(screen.getByRole('combobox', { name: label }));
  await waitFor(() => {
    const match = [...document.querySelectorAll('.ant-select-item-option-content')].find(e => e.textContent === option);
    expect(match).toBeTruthy(); fireEvent.click(match!);
  });
}
describe('material receipt form', () => {
  it('selects catalog codes, shows names, adds/removes lines and submits one receipt', async () => {
    request.mockImplementation(async (_path, method) => method === 'POST' ? { id: 'PN-NVL-000001' } : []);
    render(<App><MaterialReceipts canEdit /></App>);
    fireEvent.click(screen.getByRole('button', { name: /Tạo phiếu nhập kho/ }));
    await choose('Chọn nhà cung cấp', 'Supplier A');
    await choose('Mã NVL dòng 1', 'MAT-MI — Mì gói');
    expect(screen.getByText('Mì gói')).toBeTruthy(); expect(screen.getByText('gói')).toBeTruthy();
    fireEvent.change(screen.getByRole('spinbutton', { name: 'Số lượng dòng 1' }), { target: { value: '12' } });
    fireEvent.click(screen.getByRole('button', { name: /Thêm dòng nguyên vật liệu/ }));
    await choose('Mã NVL dòng 2', 'MAT-TRUNG — Trứng gà');
    fireEvent.click(screen.getByRole('button', { name: /Thêm dòng nguyên vật liệu/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Xóa dòng 3' }));
    expect(screen.getAllByRole('spinbutton')).toHaveLength(4);
    fireEvent.click(screen.getByRole('button', { name: 'Lưu phiếu nhập' }));
    await waitFor(() => { const errors = [...document.querySelectorAll('.ant-form-item-explain-error')].map(e => e.textContent); if (errors.length) throw new Error(errors.join(' / ')); expect(request).toHaveBeenCalledWith('/material-receipts', 'POST', {
      supplierId: 'supplier-001', note: '', items: [{ materialId: 'mat-001', quantity: 12, unitCost: 4500 }, { materialId: 'mat-002', quantity: 1, unitCost: 3000 }],
    }); }, { timeout: 3000 });
    expect(refresh).toHaveBeenCalled();
  });
  it('offers new supplier fields and blocks an empty material code', async () => {
    request.mockResolvedValue([]); render(<App><MaterialReceipts canEdit /></App>);
    fireEvent.click(screen.getByRole('button', { name: /Tạo phiếu nhập kho/ }));
    await choose('Nhà cung cấp', 'Nhập nhà cung cấp mới');
    fireEvent.change(screen.getByLabelText('Tên nhà cung cấp mới'), { target: { value: 'New Supplier' } });
    fireEvent.change(screen.getByLabelText('Điện thoại'), { target: { value: '0901234567' } });
    fireEvent.click(screen.getByRole('button', { name: 'Lưu phiếu nhập' }));
    await screen.findByText('Chọn mã NVL.');
    expect(request.mock.calls.filter(c => c[1] === 'POST')).toHaveLength(0);
  });
});
