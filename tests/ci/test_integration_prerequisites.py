import json
import unittest

from integration_prerequisites import REQUIRED, check


class IntegrationPrerequisiteTests(unittest.TestCase):
    def valid(self):
        return dict.fromkeys(REQUIRED, 'test-value-at-least-32-characters-long') | {
            'MODEL_URL': 'https://models.example/model.joblib', 'MODEL_SHA256': 'a' * 64,
            'PREVIOUS_API_IMAGE': 'registry.example/api@sha256:' + 'b' * 64,
        }

    def test_all_missing_values_are_reported(self):
        results = check({})
        self.assertEqual(len(results), len(REQUIRED))
        self.assertTrue(all(item['status'] == 'failed' for item in results))

    def test_valid_configuration_passes_without_printing_values(self):
        config = self.valid()
        results = check(config)
        self.assertTrue(all(item['status'] == 'passed' for item in results))
        self.assertNotIn(config['JWT_SECRET_KEY'], json.dumps(results))

    def test_invalid_url_digest_and_passwords_fail(self):
        for key, value in [('MODEL_URL', 'http://example.test/model'), ('MODEL_URL', 'https://user:secret@example.test/model'),
                           ('MODEL_SHA256', 'wrong'), ('PREVIOUS_API_IMAGE', 'api:latest'),
                           ('JWT_SECRET_KEY', 'short'), ('INTEGRATION_SEED_PASSWORD', 'short')]:
            with self.subTest(key=key, value=value):
                config = self.valid() | {key: value}
                self.assertEqual(next(item for item in check(config) if item['case'] == key)['status'], 'failed')
