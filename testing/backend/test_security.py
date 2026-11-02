"""Real SQL-backed API checks. Run through run.ps1 to use a fresh disposable DB."""
import concurrent.futures
import json
import os
import unittest
import urllib.error
import urllib.parse
import urllib.request
import uuid

BASE = os.environ.get('CAFE_TEST_BASE_URL', '').rstrip('/')


def request(method, path, body=None, token=None, raw=None, content_type='application/json'):
    headers = {'Content-Type': content_type}
    if token:
        headers['Authorization'] = f'Bearer {token}'
    data = raw if raw is not None else (json.dumps(body).encode() if body is not None else None)
    req = urllib.request.Request(BASE + '/api/v1' + path, data=data, headers=headers, method=method)
    try:
        res = urllib.request.urlopen(req, timeout=30)
    except urllib.error.HTTPError as error:
        res = error
    with res:
        text = res.read().decode('utf-8')
        try:
            value = json.loads(text)
        except json.JSONDecodeError:
            value = None
        return res.status, value, dict(res.headers)


class BackendSecurity(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        parsed = urllib.parse.urlsplit(BASE)
        if parsed.hostname not in ('localhost', '127.0.0.1') or os.environ.get('CAFE_TEST_ALLOW_WRITES') != '1':
            raise RuntimeError('Use testing/backend/run.ps1: these tests require an isolated local database and create test records.')
        status, body, _ = request('GET', '/health')
        if status != 200 or body.get('data', {}).get('source') != 'sql-server':
            raise RuntimeError('A real SQL Server backend is required; mock results are not accepted.')
        cls.tokens = {}
        for name in ('admin', 'owner', 'manager', 'cashier', 'staff', 'gamer'):
            cls.tokens[name] = cls.login(name)
        cls.username, cls.customer_id, cls.customer = cls.register()

    @classmethod
    def login(cls, username, password='Demo@123'):
        status, body, _ = request('POST', '/auth/login', {'username': username, 'password': password})
        if status != 200:
            raise AssertionError(f'Login fixture {username}: expected 200, got {status}: {body}')
        return body['data']['accessToken']

    @classmethod
    def register(cls):
        username = 'test_' + uuid.uuid4().hex[:12]
        status, body, _ = request('POST', '/auth/register', {'username': username, 'password': 'TestPassword123!', 'fullName': 'Khách kiểm thử', 'phone': '0987654321'})
        if status != 201:
            raise AssertionError(f'Registration fixture: expected 201, got {status}: {body}')
        return username, body['data']['id'], cls.login(username, 'TestPassword123!')

    def data(self, path, token):
        status, body, _ = request('GET', path, token=token)
        self.assertEqual(status, 200, body)
        return body['data']

    def test_01_unauthenticated_and_forged_tokens(self):
        for token in (None, 'x', '0' * 64, '{"role":"Admin"}'):
            with self.subTest(token=token):
                self.assertEqual(request('GET', '/workspace', token=token)[0], 401)
        self.assertEqual(request('GET', '/me?access_token=' + self.customer)[0], 401)

    def test_02_role_matrix_is_enforced_on_server(self):
        for role, token in self.tokens.items():
            for path, allowed in [('/accounts', {'admin'}), ('/invoices', {'owner', 'manager', 'cashier'}), ('/reports/analytics', {'owner', 'manager'})]:
                with self.subTest(role=role, path=path):
                    self.assertEqual(request('GET', path, token=token)[0], 200 if role in allowed else 403)

    def test_03_admin_and_staff_cannot_read_operational_customer_data(self):
        for role in ('admin', 'staff'):
            token = self.tokens[role]
            workspace = self.data('/workspace', token)
            for resource in ('customers', 'orders', 'topups', 'sessions', 'transactions'):
                with self.subTest(role=role, resource=resource):
                    self.assertEqual(workspace[resource], [])
                    self.assertEqual(request('GET', '/' + resource, token=token)[0], 403)
            self.assertEqual(request('GET', '/customers/' + self.customer_id, token=token)[0], 404)

    def test_04_customer_scope_and_idor(self):
        workspace = self.data('/workspace', self.customer)
        self.assertEqual([row['id'] for row in workspace['customers']], [self.customer_id])
        for key in ('accounts', 'employees', 'payroll', 'inventory', 'materials'):
            self.assertEqual(workspace[key], [], key)
        gamer_id = self.data('/me', self.tokens['gamer'])['id']
        self.assertNotEqual(gamer_id, self.customer_id)
        self.assertEqual(request('GET', '/customers/' + gamer_id, token=self.customer)[0], 404)
        for key in ('orders', 'topups', 'sessions', 'transactions'):
            self.assertTrue(all(row['customerId'] == self.customer_id for row in workspace[key]), key)

    def test_05_customer_cannot_mutate_roles_money_or_machine_commands(self):
        for method, path, body in [
            ('POST', '/accounts', {'username': 'injected', 'role': 'Admin'}),
            ('PATCH', '/accounts/a-001', {'role': 'Admin'}),
            ('POST', '/customers/' + self.customer_id + '/topup', {'amount': 1000}),
            ('POST', '/customers/' + self.customer_id + '/refund', {'amount': 1000}),
            ('POST', '/computers/pc-001/command', {'command': 'Shutdown'}),
        ]:
            with self.subTest(path=path):
                self.assertEqual(request(method, path, body, self.customer)[0], 403)

    def test_06_invalid_registration_inputs_never_throw_500(self):
        valid = {'username': 'never_created', 'password': 'TestPassword123!', 'fullName': 'Test', 'phone': '0987654321'}
        for field, value in [('username', None), ('username', '   '), ('username', 'a'), ('username', 'a' * 51), ('password', None), ('password', 'short'), ('password', 'a' * 129), ('fullName', None), ('phone', None)]:
            with self.subTest(field=field, value=value):
                status, body, _ = request('POST', '/auth/register', {**valid, field: value})
                self.assertEqual(status, 422, body)

    def test_07_duplicate_registration_is_conflict(self):
        status, body, _ = request('POST', '/auth/register', {'username': self.username, 'password': 'TestPassword123!', 'fullName': 'Other', 'phone': '0987654321'})
        self.assertEqual(status, 409, body)
        self.assertEqual(body['error']['code'], 'USERNAME_EXISTS')

    def test_08_sql_injection_does_not_authenticate(self):
        for username in ("' OR 1=1 --", 'admin\'--', 'admin; DROP TABLE App_Accounts;--'):
            with self.subTest(username=username):
                status, body, _ = request('POST', '/auth/login', {'username': username, 'password': 'wrong'})
                self.assertEqual(status, 401, body)
                self.assertEqual(body['error']['code'], 'INVALID_CREDENTIALS')

    def test_09_invalid_topup_amounts_leave_balance_and_ledger_unchanged(self):
        before = self.data('/me', self.customer)['balance']
        ledger = self.data('/transactions?pageSize=100', self.customer)
        for amount in (-1, 0, 999, 10000001):
            with self.subTest(amount=amount):
                self.assertEqual(request('POST', '/topups', {'amount': amount}, self.customer)[0], 422)
        self.assertEqual(self.data('/me', self.customer)['balance'], before)
        self.assertEqual(self.data('/transactions?pageSize=100', self.customer), ledger)

    def test_10_topup_idempotency_and_conflicting_replays(self):
        key = uuid.uuid4().hex
        payload = {'amount': 1000, 'note': 'same', 'idempotencyKey': key}
        status, first, _ = request('POST', '/topups', payload, self.customer)
        self.assertEqual(status, 200, first)
        self.assertEqual(request('POST', '/topups', payload, self.customer)[1]['data']['id'], first['data']['id'])
        for changed in ({**payload, 'amount': 2000}, {**payload, 'note': 'changed'}):
            status, body, _ = request('POST', '/topups', changed, self.customer)
            self.assertEqual(status, 409, body)
            self.assertEqual(body['error']['code'], 'IDEMPOTENCY_CONFLICT')

    def test_11_parallel_approval_credits_money_once(self):
        before = self.data('/me', self.customer)['balance']
        before_ledger = self.data('/transactions?pageSize=100', self.customer)
        status, body, _ = request('POST', '/topups', {'amount': 1200, 'idempotencyKey': uuid.uuid4().hex}, self.customer)
        self.assertEqual(status, 200, body)
        path = '/topups/' + body['data']['id'] + '/decision'
        self.assertEqual(request('POST', path, {'status': 'Approved'}, self.customer)[0], 403)
        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            futures = [pool.submit(request, 'POST', path, {'status': 'Approved'}, self.tokens['cashier']) for _ in range(2)]
            outcomes = [future.result()[0] for future in futures]
        self.assertEqual(sorted(outcomes), [200, 409])
        self.assertEqual(self.data('/me', self.customer)['balance'], before + 1200)
        self.assertEqual(len(self.data('/transactions?pageSize=100', self.customer)), len(before_ledger) + 1)

    def test_12_invalid_orders_have_no_side_effects(self):
        before = self.data('/me', self.customer)['balance']
        products = self.data('/products?pageSize=100', self.customer)
        for items in (None, [], [None], [{'productId': 'p-001', 'quantity': 0}], [{'productId': 'p-001', 'quantity': -1}], [{'productId': 'p-001', 'quantity': 1}] * 2):
            with self.subTest(items=items):
                status, body, _ = request('POST', '/orders', {'computerId': 'pc-001', 'items': items}, self.customer)
                self.assertEqual(status, 422, body)
        self.assertEqual(self.data('/me', self.customer)['balance'], before)
        self.assertEqual(self.data('/products?pageSize=100', self.customer), products)

    def test_13_logout_revokes_all_tokens_for_the_account(self):
        username, _, token = self.register()
        second = self.login(username, 'TestPassword123!')
        self.assertEqual(request('POST', '/auth/logout', {}, token)[0], 200)
        for revoked in (token, second):
            self.assertEqual(request('GET', '/me', token=revoked)[0], 401)

    def test_14_password_change_validates_and_revokes_old_tokens(self):
        username, _, token = self.register()
        for body in ({'currentPassword': None, 'newPassword': None}, {'currentPassword': 'wrong', 'newPassword': 'short'}, {'currentPassword': 'wrong', 'newPassword': 'NewPassword456!'}):
            self.assertEqual(request('POST', '/me/password', body, token)[0], 422)
        self.assertEqual(request('POST', '/me/password', {'currentPassword': 'TestPassword123!', 'newPassword': 'NewPassword456!'}, token)[0], 200)
        self.assertEqual(request('GET', '/me', token=token)[0], 401)
        self.assertEqual(request('POST', '/auth/login', {'username': username, 'password': 'TestPassword123!'})[0], 401)
        self.assertTrue(self.login(username, 'NewPassword456!'))

    def test_15_malformed_json_and_content_type(self):
        self.assertEqual(request('POST', '/auth/login', raw=b'{')[0], 400)
        self.assertEqual(request('POST', '/auth/login', raw=b'{}', content_type='text/plain')[0], 415)

    def test_16_no_credentials_or_password_hashes_in_dtos(self):
        for role in ('admin', 'manager', 'gamer'):
            text = json.dumps(self.data('/workspace', self.tokens[role])).lower()
            for forbidden in ('password', 'token_hash', 'connectionstring', 'demo@123'):
                self.assertNotIn(forbidden, text, role)

    def test_17_headers_and_no_source_files(self):
        status, _, headers = request('GET', '/health')
        self.assertEqual(status, 200)
        normalized = {key.lower(): value for key, value in headers.items()}
        self.assertEqual(normalized.get('x-content-type-options'), 'nosniff')
        self.assertEqual(normalized.get('x-frame-options'), 'DENY')
        for path in ('/src/api.ts', '/src/main.tsx', '/.env', '/appsettings.json', '/Program.cs', '/assets/index.js.map'):
            with self.subTest(path=path):
                try:
                    response = urllib.request.urlopen(BASE + path, timeout=10)
                except urllib.error.HTTPError as error:
                    response = error
                with response:
                    self.assertEqual(response.status, 404)

    def test_18_session_and_order_lifecycle_with_server_pricing(self):
        computers = self.data('/computers?pageSize=100', self.tokens['manager'])
        computer = next(row for row in computers if row['status'] == 'Available')
        products = self.data('/products?pageSize=100', self.customer)
        product = next(row for row in products if row['active'] and row['stock'] >= 2 and 0 < row['price'] < 100000)
        self.assertEqual(request('POST', '/customers/' + self.customer_id + '/topup', {'amount': 200000}, self.tokens['cashier'])[0], 200)
        # Real station telemetry is exercised here rather than against browser mocks.
        self.assertEqual(request('POST', '/machines/' + computer['id'] + '/heartbeat', {})[0], 200)
        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            futures = [pool.submit(request, 'POST', '/sessions/start', {'computerId': computer['id']}, self.customer) for _ in range(2)]
            starts = [future.result() for future in futures]
        self.assertEqual(sorted(row[0] for row in starts), [200, 409])
        session_id = next(row[1]['data']['id'] for row in starts if row[0] == 200)
        order_id = None
        try:
            other_view = self.data('/computers/' + computer['id'], self.tokens['gamer'])
            self.assertIsNone(other_view.get('customerId'))
            self.assertIsNone(other_view.get('sessionId'))
            before_balance = self.data('/me', self.customer)['balance']
            bad = {'computerId': computer['id'], 'items': [{'productId': product['id'], 'quantity': 1, 'expectedUnitPrice': product['price'] - 1}]}
            status, body, _ = request('POST', '/orders', bad, self.customer)
            self.assertEqual(status, 409, body)
            self.assertEqual(body['error']['code'], 'PRICE_CHANGED')
            self.assertEqual(self.data('/me', self.customer)['balance'], before_balance)
            payload = {'computerId': computer['id'], 'items': [{'productId': product['id'], 'quantity': 1, 'unitPrice': 1}], 'total': 1, 'idempotencyKey': uuid.uuid4().hex}
            status, body, _ = request('POST', '/orders', payload, self.customer)
            self.assertEqual(status, 200, body)
            order_id = body['data']['id']
            self.assertEqual(body['data']['total'], product['price'])
            self.assertEqual(self.data('/me', self.customer)['balance'], before_balance - product['price'])
            after_product = next(row for row in self.data('/products?pageSize=100', self.customer) if row['id'] == product['id'])
            self.assertEqual(after_product['stock'], product['stock'] - 1)
            replay = request('POST', '/orders', payload, self.customer)
            self.assertEqual(replay[0], 200, replay[1])
            self.assertEqual(replay[1]['data']['id'], order_id)
            self.assertEqual(self.data('/me', self.customer)['balance'], before_balance - product['price'])
            payload['items'][0]['quantity'] = 2
            self.assertEqual(request('POST', '/orders', payload, self.customer)[0], 409)
            path = '/orders/' + order_id + '/transition'
            self.assertEqual(request('POST', path, {'status': 'Cancelled'}, self.customer)[0], 200)
            self.assertEqual(request('POST', path, {'status': 'Cancelled'}, self.customer)[0], 409)
            self.assertEqual(self.data('/me', self.customer)['balance'], before_balance)
            restored = next(row for row in self.data('/products?pageSize=100', self.customer) if row['id'] == product['id'])
            self.assertEqual(restored['stock'], product['stock'])
            order_id = None
        finally:
            if order_id:
                request('POST', '/orders/' + order_id + '/transition', {'status': 'Cancelled'}, self.tokens['manager'])
            ended = request('POST', '/sessions/' + session_id + '/end', {}, self.customer)
            self.assertEqual(ended[0], 200, ended[1])
            self.assertEqual(request('POST', '/sessions/' + session_id + '/end', {}, self.customer)[0], 200)
            self.assertEqual(self.data('/computers/' + computer['id'], self.tokens['manager'])['status'], 'Available')
            rentals = [row for row in self.data('/transactions?pageSize=100', self.customer) if row['type'] == 'Rental']
            self.assertEqual(len(rentals), 1)


if __name__ == '__main__':
    unittest.main(verbosity=2)
