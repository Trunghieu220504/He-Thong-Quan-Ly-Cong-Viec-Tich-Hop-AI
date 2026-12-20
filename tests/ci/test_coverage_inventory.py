import json
import unittest
from pathlib import Path


class CoverageInventoryTests(unittest.TestCase):
    def test_product_chain_gaps_have_real_evidence_and_reproduction(self):
        root = Path(__file__).resolve().parents[2]
        requirements = json.loads((root / 'tests/acceptance/product-chain-coverage.json').read_text(encoding='utf-8'))
        expected = {'risk-alert-delivery', 'durable-alert-recovery', 'background-worker-recovery',
                    'alert-deep-link', 'csv-pdf-report-parity', 'concurrent-task-edit-409',
                    'file-limit-project-isolation'}
        self.assertEqual({entry['id'] for entry in requirements}, expected)
        self.assertEqual(len(requirements), len(expected))
        for entry in requirements:
            self.assertEqual(entry['status'], 'unverified')
            self.assertTrue(entry['owner'])
            self.assertTrue(entry['reason'])
            self.assertTrue(entry['reproduce'])
            self.assertTrue(entry['evidence'])
            for evidence in entry['evidence']:
                self.assertTrue((root / evidence).is_file(), evidence)

    def test_known_unimplemented_business_areas_remain_explicit(self):
        root = Path(__file__).resolve().parents[2]
        requirements = json.loads((root / 'tests/acceptance/required-coverage.json').read_text(encoding='utf-8'))
        by_id = {entry['id']: entry for entry in requirements}
        expected = {'identity-reset', 'project-milestones', 'task-subtasks', 'task-labels', 'task-comments', 'task-files'}
        self.assertEqual(set(by_id), expected)
        self.assertEqual(len(by_id), len(requirements))
        for entry in requirements:
            self.assertEqual(entry['status'], 'unverified')
            self.assertTrue(entry['owner'])
            self.assertTrue(entry['reason'])


if __name__ == '__main__':
    unittest.main()
