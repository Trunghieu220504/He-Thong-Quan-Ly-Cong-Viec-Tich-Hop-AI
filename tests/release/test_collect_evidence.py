import json
import unittest
from datetime import datetime, timezone

from collect_evidence import collect
import test_release_gate


class EvidenceCollectionTests(unittest.TestCase):
    def setUp(self):
        fixture = test_release_gate.ReleaseGateTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        self.root = fixture.root
        self.commit = fixture.commit
        self.release = fixture.release
        self.evidence = fixture.evidence
        self.now = datetime.now(timezone.utc)
        self.evidence['triage']['assessedAt'] = self.now.isoformat()
        self.candidate = self.root / 'candidate.json'
        self.candidate.write_text(json.dumps(self.release), encoding='utf-8')
        self.approval = self.root / 'approval.json'
        self.approval.write_text(json.dumps({key: self.evidence[key] for key in ('triage', 'prerequisites')}), encoding='utf-8')
        self.output = self.root / 'release-evidence.json'

    def collect(self, branch='develop', jobs=None):
        return collect(self.candidate, self.root, self.approval, self.commit, branch,
                       jobs if jobs is not None else {'acceptance': {'result': 'success'}}, self.output)

    def test_collector_hashes_all_reports(self):
        evidence = self.collect()
        self.assertEqual(evidence['reports'], self.evidence['reports'])
        self.assertTrue(self.output.is_file())

    def test_missing_report_removes_stale_success(self):
        self.collect()
        (self.root / 'deployed-artifact-e2e.xml').unlink()
        with self.assertRaises(OSError): self.collect()
        self.assertFalse(self.output.exists())

    def test_feature_branch_or_failed_job_cannot_publish(self):
        with self.assertRaises(ValueError): self.collect(branch='feature/test')
        with self.assertRaises(ValueError): self.collect(jobs={'acceptance': {'result': 'failure'}})


if __name__ == '__main__':
    unittest.main()
