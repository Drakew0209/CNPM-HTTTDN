// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { api, ApiError, readSession, writeSession } from '../../InternetCafe/apps/admin-web/src/api';

const key = 'internetcafe.session';
const session = { accessToken: 'server-issued-token', user: { id: 'e-1', username: 'staff', fullName: 'Nhân viên', role: 'Staff' as const, permissions: ['self:read'] } };
const respond = (body: unknown, status = 200) => vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })));

beforeEach(() => { localStorage.clear(); sessionStorage.clear(); });
afterEach(() => { vi.useRealTimers(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

describe('session recovery at the browser storage boundary', () => {
  it('returns null when both stores are empty', () => expect(readSession()).toBeNull());
  it('writes, reads and clears both stores, notifying the app once per write', () => {
    const changed = vi.fn(); window.addEventListener('session-changed', changed);
    try {
      writeSession(session); expect(readSession()).toEqual(session);
      expect(JSON.parse(sessionStorage.getItem(key)!)).toEqual(session);
      writeSession(null); expect(readSession()).toBeNull();
      expect(localStorage.getItem(key)).toBeNull(); expect(sessionStorage.getItem(key)).toBeNull();
      expect(changed).toHaveBeenCalledTimes(2);
    } finally { window.removeEventListener('session-changed', changed); }
  });
  it.each(['{', 'null', '[]', '1', '"text"', '{}'])('ignores corrupt or wrong-shaped stored JSON: %s', raw => {
    localStorage.setItem(key, raw); expect(readSession()).toBeNull();
  });
  it.each([
    { ...session, accessToken: '' }, { ...session, accessToken: '   ' }, { ...session, accessToken: 123 },
    { ...session, user: null }, { ...session, user: { ...session.user, fullName: null } },
    { ...session, user: { ...session.user, role: 'SuperAdmin' } },
    { ...session, user: { ...session.user, permissions: [1] } },
  ])('rejects incomplete sessions without crashing the app: %j', invalid => {
    localStorage.setItem(key, JSON.stringify(invalid)); expect(readSession()).toBeNull();
  });
  it('recovers from valid sessionStorage when localStorage has invalid JSON', () => {
    localStorage.setItem(key, '{'); sessionStorage.setItem(key, JSON.stringify(session));
    expect(readSession()).toEqual(session);
  });
  it('recovers when access to localStorage is blocked', () => {
    sessionStorage.setItem(key, JSON.stringify(session));
    vi.spyOn(window, 'localStorage', 'get').mockImplementation(() => { throw new DOMException('Blocked', 'SecurityError'); });
    expect(readSession()).toEqual(session);
  });
  it('still updates sessionStorage when writing localStorage fails', () => {
    vi.spyOn(window, 'localStorage', 'get').mockImplementation(() => { throw new DOMException('Blocked', 'SecurityError'); });
    expect(() => writeSession(session)).not.toThrow(); expect(readSession()).toEqual(session);
    writeSession(null); expect(sessionStorage.getItem(key)).toBeNull();
  });
});

describe('API transport, errors and credential lifecycle', () => {
  it('sends no Authorization header and no body for an anonymous GET', async () => {
    respond({ data: [] }); expect(await api('/products')).toEqual([]);
    const [url, init] = vi.mocked(fetch).mock.calls[0];
    expect(url).toBe('/api/v1/products'); expect(init?.headers).not.toHaveProperty('Authorization');
    expect(init?.body).toBeUndefined();
  });
  it('sends only the token, method and serialized payload; unwraps data including null', async () => {
    writeSession(session); respond({ data: null });
    expect(await api('/me', 'PATCH', { fullName: 'Tên mới' })).toBeNull();
    const [, init] = vi.mocked(fetch).mock.calls[0];
    expect(init).toMatchObject({ method: 'PATCH', headers: { Authorization: `Bearer ${session.accessToken}`, 'Content-Type': 'application/json' }, body: '{"fullName":"Tên mới"}' });
    expect(init?.body).not.toContain('server-issued-token');
  });
  it('retains structured validation fields and status', async () => {
    respond({ error: { code: 'VALIDATION_ERROR', message: 'Số tiền không hợp lệ', fields: { amount: 'positive' } } }, 422);
    await expect(api('/topups', 'POST', { amount: -1 })).rejects.toMatchObject({ status: 422, code: 'VALIDATION_ERROR', message: 'Số tiền không hợp lệ', fields: { amount: 'positive' } });
  });
  it('clears both stores when a protected request returns 401', async () => {
    writeSession(session); respond({ error: { code: 'UNAUTHENTICATED' } }, 401);
    await expect(api('/workspace')).rejects.toBeInstanceOf(ApiError); expect(readSession()).toBeNull();
  });
  it('does not discard an existing session for a failed login', async () => {
    writeSession(session); respond(null, 401);
    await expect(api('/auth/login', 'POST', {})).rejects.toMatchObject({ status: 401 }); expect(readSession()).toEqual(session);
  });
  it.each([403, 404, 409, 429, 500, 503])('preserves the session and exact status on HTTP %i', async status => {
    writeSession(session); respond(null, status);
    await expect(api('/workspace')).rejects.toMatchObject({ status, code: 'HTTP_ERROR' }); expect(readSession()).toEqual(session);
  });
  it('handles HTML error bodies without exposing server text', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('<html>private stack trace</html>', { status: 502 })));
    await expect(api('/workspace')).rejects.toMatchObject({ status: 502, code: 'HTTP_ERROR', message: 'Máy chủ trả lỗi 502' });
  });
  it.each([null, {}, [], 'unexpected text', 42])('rejects malformed successful envelopes: %j', async body => {
    respond(body); await expect(api('/workspace')).rejects.toMatchObject({ code: 'INVALID_RESPONSE' });
  });
  it('handles empty success bodies without returning undefined as valid data', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status: 204 })));
    await expect(api('/workspace')).rejects.toMatchObject({ code: 'INVALID_RESPONSE' });
  });
  it.each([true, false])('provides a useful error when navigator.onLine is %s', async online => {
    vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(online);
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('private network detail')));
    await expect(api('/workspace')).rejects.toThrow(online ? 'Không kết nối được máy chủ' : 'Bạn đang mất kết nối mạng');
  });
  it('aborts at 12 seconds and cleans up the timeout', async () => {
    vi.useFakeTimers();
    vi.stubGlobal('fetch', vi.fn((_url, init) => new Promise((_resolve, reject) => init!.signal!.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError'))))));
    const result = expect(api('/workspace')).rejects.toThrow('Không kết nối được máy chủ');
    await vi.advanceTimersByTimeAsync(12_000); await result; expect(vi.getTimerCount()).toBe(0);
  });
  it('removes the timeout immediately on success or a structured error', async () => {
    vi.useFakeTimers(); respond({ data: [] }); await api('/products'); expect(vi.getTimerCount()).toBe(0);
    respond({}, 500); await expect(api('/products')).rejects.toBeInstanceOf(ApiError); expect(vi.getTimerCount()).toBe(0);
  });
});
