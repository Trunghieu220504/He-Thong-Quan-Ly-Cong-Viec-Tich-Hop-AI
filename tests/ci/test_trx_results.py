import tempfile
import unittest
from pathlib import Path

from check_results import check_report
from coverage_gate import passed_cases


class TrxResultTests(unittest.TestCase):
    def report(self, outcome='Passed', total='1', summary='Completed', extra=''):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        path = Path(folder.name) / 'api.trx'
        path.write_text(f'''<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
<Results><UnitTestResult testName="Api.Tests.Flow.RealCase" outcome="{outcome}"/>{extra}</Results>
<ResultSummary outcome="{summary}"><Counters total="{total}" executed="1" passed="1" failed="0" notExecuted="0"/></ResultSummary>
</TestRun>''', encoding='utf-8')
        return path

    def test_completed_run_provides_exact_case_identifiers(self):
        path = self.report()
        self.assertEqual(check_report(path), 1)
        self.assertEqual(passed_cases(path), {'Api.Tests.Flow.RealCase'})

    def test_failed_skipped_incomplete_or_forged_counters_do_not_pass(self):
        for kwargs in ({'outcome': 'Failed'}, {'outcome': 'NotExecuted'},
                       {'summary': 'Aborted'}, {'total': '2'},
                       {'extra': '<UnitTestResult testName="Api.Tests.Flow.RealCase" outcome="Passed"/>'}):
            with self.subTest(kwargs=kwargs):
                with self.assertRaises(ValueError): check_report(self.report(**kwargs))
