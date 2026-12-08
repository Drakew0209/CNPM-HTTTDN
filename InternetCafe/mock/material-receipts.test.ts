import { beforeEach, describe, expect, it } from 'vitest';
import { createMockEngine } from './engine';

describe('Material receipt main/subform API', () => {
  let engine: ReturnType<typeof createMockEngine>, manager: string;
  const call = (body: unknown, token = manager) => engine.handle('POST', '/api/v1/material-receipts', body, token);
  const lines = [{ materialId: 'mat-001', quantity: 12, unitCost: 4500 }, { materialId: 'mat-002', quantity: 2.5, unitCost: 3000 }];
  beforeEach(() => {
    engine = createMockEngine(); manager = engine.handle('POST', '/api/v1/auth/login', { username: 'manager', password: 'Demo@123' }).body.data.accessToken;
  });
  it('saves one receipt with multiple existing codes and updates stock', () => {
    const supplierId = engine.snapshot().suppliers[0].id;
    const result = call({ supplierId, items: lines }); expect(result.status).toBe(201);
    expect(result.body.data.items.map((l: { code: string }) => l.code)).toEqual(['MAT-MIGOI', 'MAT-TRUNG']);
    expect(engine.snapshot().materials.map(m => m.stockQuantity)).toEqual([132, 87.5, 2500]);
    expect(engine.handle('GET', '/api/v1/material-receipts', undefined, manager).body.data).toHaveLength(1);
  });
  it('creates a supplier with the receipt', () => {
    const before = engine.snapshot().suppliers.length;
    expect(call({ newSupplier: { name: 'Nhà cung cấp mới', phone: '0901234567' }, items: lines }).status).toBe(201);
    expect(engine.snapshot().suppliers).toHaveLength(before + 1);
    expect(engine.snapshot()['material-receipts'][0].supplierName).toBe('Nhà cung cấp mới');
  });
  it.each([
    { items: [] }, { items: [lines[0], lines[0]] }, { items: [...lines, { materialId: 'unknown', quantity: 1, unitCost: 1 }] },
    { items: [{ ...lines[0], quantity: 0 }] }, { items: [{ ...lines[0], quantity: 0.001 }] },
    { items: [{ ...lines[0], unitCost: -1 }] }, { items: [{ ...lines[0], quantity: '12' }] },
    { items: lines, newSupplier: { name: '', phone: 'abc' } },
  ])('leaves all state unchanged for invalid data: %j', payload => {
    const before = engine.snapshot();
    const result = call({ newSupplier: { name: 'New supplier', phone: '0901234567' }, ...payload });
    expect(result.status).toBeGreaterThanOrEqual(400); expect(engine.snapshot()).toEqual(before);
  });
  it('denies a cashier and rejects simultaneous supplier modes', () => {
    const cashier = engine.handle('POST', '/api/v1/auth/login', { username: 'cashier', password: 'Demo@123' }).body.data.accessToken;
    expect(call({ supplierId: engine.snapshot().suppliers[0].id, items: lines }, cashier).status).toBe(403);
    expect(call({ supplierId: engine.snapshot().suppliers[0].id, newSupplier: { name: 'New', phone: '0901234567' }, items: lines }).status).toBe(422);
  });
});
