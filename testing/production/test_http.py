"""Smoke tests against the published ASP.NET production app; run via backend/run.ps1."""
import json
import os
import re
import unittest
import urllib.error
import urllib.request

BASE = os.environ['CAFE_TEST_BASE_URL']


def get(path):
    try:
        response = urllib.request.urlopen(BASE + path, timeout=20)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        return response.status, response.read().decode('utf-8'), response.headers


class ProductionHttp(unittest.TestCase):
    def test_01_spa_deep_links_serve_built_html(self):
        for path in ('/', '/login', '/management/overview'):
            with self.subTest(path=path):
                status, body, headers = get(path)
                self.assertEqual(status, 200)
                self.assertIn('text/html', headers['Content-Type'])
                self.assertRegex(body, r'/assets/[^"\s]+\.js')
                self.assertNotIn('/src/main.tsx', body)
                self.assertEqual(headers['X-Content-Type-Options'], 'nosniff')

    def test_02_published_bundle_excludes_mock_and_credentials(self):
        _, html, _ = get('/login')
        asset = re.search(r'src="(/assets/[^"\s]+\.js)"', html)
        self.assertIsNotNone(asset)
        status, body, headers = get(asset.group(1))
        self.assertEqual(status, 200)
        self.assertRegex(headers['Content-Type'], r'(javascript|ecmascript)')
        for forbidden in ('Demo@123', 'createMockEngine', 'mockServiceWorker', 'sourceMappingURL=', 'sourcesContent'):
            self.assertNotIn(forbidden, body)

    def test_03_source_and_config_files_are_not_served(self):
        for path in ('/src/api.ts', '/src/main.tsx', '/Program.cs', '/appsettings.json', '/.env', '/.git/config', '/assets/index.js.map', '/mockServiceWorker.js'):
            with self.subTest(path=path):
                status, body, _ = get(path)
                if status == 200:
                    # Extensionless unknown routes may return the public SPA, never file content.
                    self.assertEqual(body, get('/login')[1])
                else:
                    self.assertEqual(status, 404)

    def test_04_api_unknown_routes_do_not_return_spa_html(self):
        status, body, _ = get('/api/v1/nonexistent-route')
        self.assertEqual(status, 404)
        self.assertNotIn('<html', body.lower())

    def test_05_protected_api_requires_server_token(self):
        self.assertEqual(get('/api/v1/workspace')[0], 401)

    def test_06_production_does_not_recreate_removed_demo_account(self):
        # run.ps1 removes owner from the disposable DB before starting Production.
        payload = json.dumps({'username': 'owner', 'password': 'Demo@123'}).encode()
        req = urllib.request.Request(BASE + '/api/v1/auth/login', data=payload, headers={'Content-Type': 'application/json'})
        with self.assertRaises(urllib.error.HTTPError) as failure:
            urllib.request.urlopen(req, timeout=20)
        self.assertEqual(failure.exception.code, 401)


if __name__ == '__main__':
    unittest.main(verbosity=2)
