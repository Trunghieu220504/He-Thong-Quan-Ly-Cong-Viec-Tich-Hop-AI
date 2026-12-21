import tempfile
import json
import unittest
from pathlib import Path

from check_results import REQUIRED_JSON_CASES, check_report


class ResultGateTests(unittest.TestCase):
    def json_report(self, cases, name='results.json'):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        path = Path(directory.name) / name
        path.write_text(json.dumps(cases), encoding='utf-8')
        return path

    def test_json_pass(self):
        self.assertEqual(check_report(self.json_report([{'case': 'outage', 'owner': 'Integration', 'status': 'passed'}])), 1)

    def test_json_missing_or_failed_is_not_skipped_to_green(self):
        for status in ('missing', 'failed', 'skipped', 'blocked', None):
            with self.subTest(status=status), self.assertRaises(ValueError):
                check_report(self.json_report([{'case': 'outage', 'owner': 'Integration', 'status': status}]))

    def test_json_empty_or_wrong_shape_is_rejected(self):
        for cases in ([], {}, ['not-a-result'], [{'case': 'no-owner', 'status': 'passed'}]):
            with self.subTest(cases=cases), self.assertRaises(ValueError):
                check_report(self.json_report(cases))

    def test_json_duplicate_cases_are_rejected(self):
        case = {'case': 'outage', 'owner': 'Integration', 'status': 'passed'}
        with self.assertRaises(ValueError):
            check_report(self.json_report([case, case]))

    def test_resilience_requires_every_dependency_outage_and_recovery(self):
        cases = [{'case': case, 'owner': 'Integration', 'status': 'passed'}
                 for case in sorted(REQUIRED_JSON_CASES['management-resilience.json'])]
        self.assertEqual(check_report(self.json_report(cases, 'management-resilience.json')), 5)
        with self.assertRaises(ValueError):
            check_report(self.json_report(cases[:-1], 'management-resilience.json'))

    def report(self, xml):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        path = Path(directory.name) / "results.xml"
        path.write_text(xml, encoding="utf-8")
        return path

    def test_passing_cases(self):
        self.assertEqual(check_report(self.report('<testsuite tests="1"><testcase name="real API"/></testsuite>')), 1)

    def test_missing_report(self):
        with self.assertRaises(ValueError):
            check_report(self.report('<testsuite/>').with_name('absent.xml'))

    def test_empty_report(self):
        with self.assertRaises(ValueError):
            check_report(self.report('<testsuite tests="0"/>'))

    def test_failure_error_skip_are_rejected(self):
        for tag in ('failure', 'error', 'skipped'):
            with self.subTest(tag=tag), self.assertRaises(ValueError):
                check_report(self.report(f'<testsuite><testcase name="required"><{tag}/></testcase></testsuite>'))

    def test_suite_failure_cannot_be_hidden_by_passing_case(self):
        with self.assertRaises(ValueError):
            check_report(self.report('<testsuite errors="1"><testcase name="other"/></testsuite>'))

    def test_disabled_suite_is_rejected(self):
        with self.assertRaises(ValueError):
            check_report(self.report('<testsuite disabled="1"><testcase name="other"/></testsuite>'))


if __name__ == '__main__':
    unittest.main()
