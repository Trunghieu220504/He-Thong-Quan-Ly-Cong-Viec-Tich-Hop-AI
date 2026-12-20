import unittest
from security_probe import check_csp, origin, probe

CSP = "default-src 'self'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'"


class SecurityProbeTests(unittest.TestCase):
    def transport(self, url, method='GET', headers=None):
        if url.startswith('http://'):
            return 308, {'location': 'https://web.example/'}
        if url == 'https://web.example/':
            return 200, {'content-security-policy': CSP, 'strict-transport-security': 'max-age=31536000; includeSubDomains'}
        if method == 'OPTIONS':
            return 204, {'access-control-allow-origin': 'https://web.example'} if headers['Origin'] == 'https://web.example' else {}
        return 200, {}

    def test_all_security_checks_execute(self):
        results = probe('https://web.example', 'https://api.example', 'http://web.example', self.transport)
        self.assertEqual(len(results), 6)
        self.assertTrue(all(result['status'] == 'passed' for result in results))

    def test_http_or_credentialed_api_urls_are_rejected(self):
        for value in ('http://api.example', 'https://user:secret@api.example', 'https://api.example/path'):
            with self.subTest(value=value), self.assertRaises(ValueError): origin(value)

    def test_unsafe_or_missing_csp_is_rejected(self):
        for value in ('', CSP + "; script-src 'unsafe-inline'", CSP + '; connect-src *'):
            with self.subTest(value=value), self.assertRaises(ValueError): check_csp(value)

    def test_cors_wildcard_is_not_accepted(self):
        def transport(url, method='GET', headers=None):
            if method == 'OPTIONS': return 204, {'access-control-allow-origin': '*'}
            return self.transport(url, method, headers)
        results = probe('https://web.example', 'https://api.example', 'http://web.example', transport)
        self.assertEqual(sum(case['status'] == 'failed' for case in results), 2)

    def test_network_failure_does_not_become_green(self):
        def transport(*args): raise TimeoutError('fixture failure')
        results = probe('https://web.example', 'https://api.example', 'http://web.example', transport)
        self.assertTrue(all(case['status'] == 'failed' for case in results))


if __name__ == '__main__':
    unittest.main()
