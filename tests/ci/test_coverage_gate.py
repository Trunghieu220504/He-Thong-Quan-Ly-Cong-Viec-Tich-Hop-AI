import hashlib
import json
import tempfile
import unittest
from pathlib import Path

from coverage_gate import evaluate


class CoverageGateTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.commit = 'a' * 40
        self.entries = [dict(id='area', owner='module-owner', status='unverified', reason='Needs acceptance')]
        self.manifest = self.root / 'inventory.json'
        self.report = self.root / 'actual.xml'
        self.report.write_text('<testsuite><testcase classname="Flow" name="real-case"/></testsuite>', encoding='utf-8')

    def evaluate(self):
        self.manifest.write_text(json.dumps(self.entries), encoding='utf-8')
        return evaluate([self.manifest], self.root, self.commit)

    def mapping(self):
        self.entries[0]['acceptance'] = dict(report='actual.xml', cases=['Flow::real-case'])

    def test_unmapped_item_remains_blocked(self):
        self.assertEqual(self.evaluate()[0]['status'], 'unverified')

    def test_reviewed_mapping_can_pass_without_editing_status(self):
        self.mapping()
        result = self.evaluate()[0]
        self.assertEqual(result['status'], 'passed')
        self.assertEqual(result['commit'], self.commit)
        self.assertEqual(result['sha256'], hashlib.sha256(self.report.read_bytes()).hexdigest())

    def test_missing_failed_skipped_or_unrelated_reports_do_not_close_area(self):
        self.mapping()
        for body in ('<testsuite/>', '<testsuite><testcase name="other"/></testsuite>',
                     '<testsuite><testcase classname="Flow" name="real-case"><skipped/></testcase></testsuite>',
                     '<testsuite><testcase classname="Flow" name="real-case"><failure/></testcase></testsuite>'):
            with self.subTest(body=body):
                self.report.write_text(body, encoding='utf-8')
                self.assertEqual(self.evaluate()[0]['status'], 'failed')
        self.report.unlink()
        self.assertEqual(self.evaluate()[0]['status'], 'failed')

    def test_path_escape_and_empty_cases_are_rejected(self):
        self.mapping()
        self.entries[0]['acceptance']['report'] = '../outside.xml'
        self.assertEqual(self.evaluate()[0]['status'], 'failed')
        self.entries[0]['acceptance'] = dict(report='actual.xml', cases=[])
        self.assertEqual(self.evaluate()[0]['status'], 'failed')

    def test_manual_pass_empty_inventory_and_duplicate_ids_are_rejected(self):
        original = self.entries
        for entries in ([], original * 2, [dict(original[0], status='passed')]):
            with self.subTest(entries=entries):
                self.entries = entries
                with self.assertRaises(ValueError): self.evaluate()

    def test_commit_must_be_exact(self):
        self.commit = 'develop'
        with self.assertRaises(ValueError): self.evaluate()


if __name__ == '__main__':
    unittest.main()
