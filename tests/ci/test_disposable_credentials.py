import unittest

from disposable_credentials import CREDENTIAL_BYTES, create
from integration_prerequisites import check


class DisposableCredentialTests(unittest.TestCase):
    def test_each_run_uses_new_values_and_satisfies_application_limits(self):
        first, second = create({}), create({})
        self.assertEqual(set(first), set(CREDENTIAL_BYTES))
        self.assertTrue(all(first[key] != second[key] for key in first))
        results = check(first)
        self.assertTrue(all(result['status'] == 'passed' for result in results if result['case'] in first))

    def test_existing_secrets_and_supplied_artifacts_are_not_replaced(self):
        env = dict.fromkeys(CREDENTIAL_BYTES, 'already-set') | {'MODEL_URL': 'https://approved.example/model', 'MODEL_SHA256': 'a' * 64}
        self.assertEqual(create(env), {})

    def test_whitespace_is_missing_and_only_credentials_are_generated(self):
        results = create({'POSTGRES_PASSWORD': '  '})
        self.assertEqual(set(results), set(CREDENTIAL_BYTES))
        self.assertNotIn('MODEL_FILE', results)
        self.assertNotIn('MODEL_SHA256', results)
        self.assertNotIn('PREVIOUS_API_IMAGE', results)
