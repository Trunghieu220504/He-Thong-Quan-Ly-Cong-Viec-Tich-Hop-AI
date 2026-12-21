"""Create credentials only for the disposable integration stack, never production."""
import os
import secrets

CREDENTIAL_BYTES = {
    'POSTGRES_PASSWORD': 24,
    'JWT_SECRET_KEY': 32,
    'STORAGE_ACCESS_KEY': 8,
    'STORAGE_SECRET_KEY': 24,
    'INTEGRATION_SEED_PASSWORD': 24,
}


def create(environment):
    return {name: secrets.token_hex(length) for name, length in CREDENTIAL_BYTES.items()
            if not environment.get(name, '').strip()}


if __name__ == '__main__':
    if not os.environ.get('GITHUB_ACTIONS') or not os.environ.get('GITHUB_ENV'):
        raise SystemExit('Disposable credentials must be initialized inside the CI runner')
    credentials = create(os.environ)
    with open(os.environ['GITHUB_ENV'], 'a', encoding='utf-8') as stream:
        for name, value in credentials.items():
            print(f'::add-mask::{value}')
            stream.write(f'{name}={value}\n')
    print(f'Initialized {len(credentials)} ephemeral integration credentials (values masked)')
