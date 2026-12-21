"""Read-only deployed HTTPS checks. Never disable certificate validation."""
import argparse
import json
import re
import ssl
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        return None


def origin(url, scheme='https'):
    value = urllib.parse.urlsplit(url)
    if value.scheme != scheme or not value.hostname or value.username or value.password or value.query or value.fragment:
        raise ValueError(f'An explicit {scheme.upper()} origin without credentials is required')
    if value.path not in ('', '/'):
        raise ValueError('Deployment URL must be an origin, not an arbitrary path')
    return f'{value.scheme}://{value.netloc}'


def fetch(url, method='GET', headers=None):
    opener = urllib.request.build_opener(NoRedirect(), urllib.request.HTTPSHandler(context=ssl.create_default_context()))
    request = urllib.request.Request(url, method=method, headers=headers or {})
    try:
        with opener.open(request, timeout=15) as response:
            return response.status, {key.lower(): value for key, value in response.headers.items()}
    except urllib.error.HTTPError as error:
        return error.code, {key.lower(): value for key, value in error.headers.items()}


def check_csp(value):
    directives = {}
    for part in value.split(';'):
        pieces = part.split()
        if not pieces:
            continue
        if pieces[0] in directives:
            raise ValueError('Duplicate CSP directives are ambiguous')
        directives[pieces[0]] = pieces[1:]
    for key in ('default-src', 'object-src', 'base-uri', 'frame-ancestors'):
        if not directives.get(key):
            raise ValueError(f'CSP requires {key}')
    if directives['object-src'] != ["'none'"]:
        raise ValueError('CSP must disable embedded objects')
    for sources in directives.values():
        if any(item in ('*', "'unsafe-inline'", "'unsafe-eval'", 'http:') or item.startswith('http://') for item in sources):
            raise ValueError('CSP includes a prohibited broad or insecure source')


def probe(web_url, api_url, http_url, transport=fetch):
    web = origin(web_url)
    api = origin(api_url)
    plain = origin(http_url, 'http')
    results = []

    def run(name, action):
        try:
            action()
            results.append({'case': name, 'owner': 'Deployment / security owner', 'status': 'passed'})
        except Exception as error:
            # Do not persist server responses, credentials or signed artifact URLs.
            results.append({'case': name, 'owner': 'Deployment / security owner', 'status': 'failed',
                            'reason': type(error).__name__, 'reproduce': f'Rerun security_probe.py; case: {name}'})

    def ready(path):
        status, _ = transport(api + path)
        if status != 200:
            raise ValueError('Deployed health endpoint did not return 200 over verified TLS')

    def web_security():
        status, headers = transport(web + '/')
        if status != 200:
            raise ValueError('Deployed web did not return 200 over verified TLS')
        check_csp(headers.get('content-security-policy', ''))
        hsts = re.search(r'(?:^|;)\s*max-age=(\d+)(?:;|$)', headers.get('strict-transport-security', ''), re.I)
        if hsts is None or int(hsts[1]) <= 0:
            raise ValueError('HSTS is absent or disabled')

    def redirect():
        status, headers = transport(plain + '/')
        target = urllib.parse.urlsplit(urllib.parse.urljoin(plain + '/', headers.get('location', '')))
        if status not in (301, 302, 307, 308) or f'{target.scheme}://{target.netloc}' != web:
            raise ValueError('HTTP must redirect to the exact expected HTTPS origin')

    def cors_allowed():
        status, headers = transport(api + '/api/projects/', 'OPTIONS',
                                    {'Origin': web, 'Access-Control-Request-Method': 'GET'})
        if status not in (200, 204) or headers.get('access-control-allow-origin') != web:
            raise ValueError('Expected browser origin is not explicitly allowed')

    def cors_denied():
        _, headers = transport(api + '/api/projects/', 'OPTIONS',
                               {'Origin': 'https://untrusted.example.invalid', 'Access-Control-Request-Method': 'GET'})
        if headers.get('access-control-allow-origin'):
            raise ValueError('Untrusted browser origin was allowed')

    run('https-liveness', lambda: ready('/health'))
    run('https-readiness', lambda: ready('/health/ready'))
    run('https-web-csp-hsts', web_security)
    run('http-to-https', redirect)
    run('cors-allowed-origin', cors_allowed)
    run('cors-denied-origin', cors_denied)
    return results


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--web-url', required=True)
    parser.add_argument('--api-url', required=True)
    parser.add_argument('--http-url', required=True)
    parser.add_argument('--report', default='artifacts/deployment-security.json')
    args = parser.parse_args()
    results = probe(args.web_url, args.api_url, args.http_url)
    path = Path(args.report)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(results, indent=2), encoding='utf-8')
    if any(case['status'] != 'passed' for case in results):
        raise SystemExit('Deployed security checks failed; see the owner/reproduction report')
