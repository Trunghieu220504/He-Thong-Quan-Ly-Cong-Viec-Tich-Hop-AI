"""Report all missing supplied-artifact prerequisites without exposing secrets."""
import argparse
import json
import os
import re
from pathlib import Path
from urllib.parse import urlsplit

REQUIRED = ('MODEL_URL', 'MODEL_VERSION', 'MODEL_SHA256', 'PREVIOUS_API_IMAGE',
            'POSTGRES_PASSWORD', 'JWT_SECRET_KEY', 'STORAGE_ACCESS_KEY',
            'STORAGE_SECRET_KEY', 'INTEGRATION_SEED_PASSWORD')


def check(environment):
    results = []
    for key in REQUIRED:
        value = environment.get(key, '')
        reason = None
        if not value.strip():
            reason = f'Missing repository variable/secret: {key}'
        elif key == 'MODEL_SHA256' and not re.fullmatch(r'[a-fA-F0-9]{64}', value):
            reason = 'MODEL_SHA256 must contain exactly 64 hex characters'
        elif key == 'MODEL_URL':
            try:
                url = urlsplit(value)
                if url.scheme != 'https' or not url.hostname or url.username or url.password:
                    reason = 'MODEL_URL must be an HTTPS URL without embedded credentials'
            except ValueError:
                reason = 'MODEL_URL is invalid'
        elif key == 'PREVIOUS_API_IMAGE' and not re.fullmatch(r'[^\s@]+@sha256:[a-fA-F0-9]{64}', value):
            reason = 'PREVIOUS_API_IMAGE must be pinned by digest'
        elif key == 'JWT_SECRET_KEY' and len(value) < 32:
            reason = 'JWT_SECRET_KEY requires at least 32 characters'
        elif key == 'INTEGRATION_SEED_PASSWORD' and (len(value) < 12 or len(value.encode('utf-8')) > 72):
            reason = 'INTEGRATION_SEED_PASSWORD requires at least 12 characters and at most 72 UTF-8 bytes'
        results.append(dict(case=key, owner='Integration @Xuanhoa1310 / artifact owner',
                            status='failed' if reason else 'passed', reason=reason))
    return results


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--report', default='artifacts/integration-prerequisites.json')
    args = parser.parse_args()
    results = check(os.environ)
    path = Path(args.report)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(results, indent=2), encoding='utf-8')
    failures = [item for item in results if item['status'] != 'passed']
    for item in failures:
        print(f"::error::{item['reason']}")
    if failures:
        raise SystemExit('Integration prerequisites are incomplete; see integration-prerequisites.json')
