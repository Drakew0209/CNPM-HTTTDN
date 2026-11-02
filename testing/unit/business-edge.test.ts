import { beforeEach, describe, expect, it } from 'vitest';
import { createMockEngine } from '../../InternetCafe/mock/engine';

describe('simulator input boundaries and rollback invariants (not SQL-backend evidence)', () => {
  let engine: ReturnType<typeof createMockEngine>, customer: string, manager: string;
  const call = (method: string, path: string, body?: unknown, token = customer) => engine.handle(method, `/api/v1${path}`, body, token);
  beforeEach(() => {
    engine = createMockEngine({ now: () => new Date('2026-10-03T05:00:00Z') });
    [customer, manager] = ['gamer', 'manager'].map(username => engine.handle('POST', '/api/v1/auth/login', { username, password: 'Demo@123' }).body.data.accessToken);
  });

  it.each([-1, 0, 999, 10_000_001, 1000.5, '1000', null, Number.NaN, Number.POSITIVE_INFINITY])('rejects invalid topup amount %j without changing state', amount => {
    const before = engine.snapshot();
    expect(call('POST', '/topups', { amount }).status).toBe(422);
    expect(engine.snapshot()).toEqual(before);
  });
  it.each([1000, 10_000_000])('accepts topup boundary %i as Pending without crediting the wallet', amount => {
    const before = engine.snapshot().customers.find(row => row.id === 'c-001')!.balance;
    const response = call('POST', '/topups', { amount });
    expect(response.status).toBe(201); expect(response.body.data).toMatchObject({ amount, status: 'Pending' });
    expect(engine.snapshot().customers.find(row => row.id === 'c-001')!.balance).toBe(before);
  });
  it.each([-1, 0, 1.5, '1', null, Number.MAX_SAFE_INTEGER])('rejects invalid order quantity %j atomically', quantity => {
    expect(call('POST', '/sessions/start', { computerId: 'pc-01' }).status).toBe(201);
    const before = engine.snapshot();
    const result = call('POST', '/orders', { computerId: 'pc-01', items: [{ productId: 'p-001', quantity }] });
    expect(result.status).toBe(422); expect(engine.snapshot()).toEqual(before);
  });
  it.each([null, [], {}, [null]])('rejects an invalid cart %j without a partial order', items => {
    call('POST', '/sessions/start', { computerId: 'pc-01' }); const before = engine.snapshot();
    expect(call('POST', '/orders', { computerId: 'pc-01', items }).status).toBe(422);
    expect(engine.snapshot()).toEqual(before);
  });
  it.each(['', 'short', 'a'.repeat(129)])('rejects an invalid idempotency key length %j', idempotencyKey => {
    const before = engine.snapshot();
    expect(call('POST', '/topups', { amount: 1000, idempotencyKey }).status).toBe(422);
    expect(engine.snapshot()).toEqual(before);
  });
  it('does not consume an idempotency key for a rejected request', () => {
    const idempotencyKey = 'retry-after-invalid';
    expect(call('POST', '/topups', { amount: -1, idempotencyKey }).status).toBe(422);
    expect(call('POST', '/topups', { amount: 1000, idempotencyKey }).status).toBe(201);
  });
  it.each(['page=0', 'page=-1', 'page=1.5', 'page=abc', 'pageSize=0', 'pageSize=101', 'pageSize=abc', 'order=sideways', 'from=2026-02-30', 'from=2026-10-04&to=2026-10-03'])('rejects invalid list query %s', query => {
    expect(call('GET', '/products?' + query).status).toBe(422);
  });
  it('returns an empty page beyond the last row while retaining the correct total', () => {
    const result = call('GET', '/products?page=999&pageSize=100');
    expect(result.status).toBe(200); expect(result.body.data).toEqual([]);
    expect(result.body.meta).toMatchObject({ total: 5, page: 999, pageSize: 100 });
  });
  it.each(['balance', 'role', 'password', 'customerId', 'status'])('rejects mass assignment of profile field %s', field => {
    const before = engine.snapshot();
    expect(call('PATCH', '/me', { [field]: 'Admin' }).status).toBe(422);
    expect(engine.snapshot()).toEqual(before);
  });
  it('checks authentication again before replaying an idempotent financial response', () => {
    const input = { amount: 1000, idempotencyKey: 'before-ban-replay' };
    expect(call('POST', '/topups', input).status).toBe(201);
    expect(call('PATCH', '/customers/c-001', { status: 'Banned' }, manager).status).toBe(200);
    const before = engine.snapshot();
    expect(call('POST', '/topups', input).status).toBe(403); expect(engine.snapshot()).toEqual(before);
  });
  it('keeps exported snapshots independent from internal state', () => {
    const snapshot = engine.snapshot(); snapshot.customers[0].balance = 999999999;
    expect(engine.snapshot().customers[0].balance).not.toBe(999999999);
  });
});
