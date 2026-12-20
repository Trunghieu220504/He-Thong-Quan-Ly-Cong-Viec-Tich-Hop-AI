import copy
import hashlib
import json
import tempfile
import unittest
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

from release_gate import PREREQUISITES, REPORTS, validate_release
from check_results import REQUIRED_JSON_CASES


class ReleaseGateTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        model = self.root / 'model.joblib'
        model.write_bytes(b'unit fixture only: not a trained model')
        self.commit = 'a' * 40
        self.now = datetime(2026, 12, 20, 8, tzinfo=timezone.utc)
        self.release = {'branch': 'develop', 'commit': self.commit,
                        'images': {name: f'registry.example/{name}@sha256:' + 'b' * 64 for name in ('api', 'web', 'ai')},
                        'deployment': {'webUrl': 'https://web.example', 'apiUrl': 'https://api.example', 'httpUrl': 'http://web.example'},
                        'model': {'version': 'owner-version', 'sha256': hashlib.sha256(model.read_bytes()).hexdigest(), 'file': 'model.joblib'}}
        self.evidence = {'branch': 'develop', 'commit': self.commit, 'images': copy.deepcopy(self.release['images']),
                         'deployment': copy.deepcopy(self.release['deployment']),
                         'model': {key: self.release['model'][key] for key in ('version', 'sha256')},
                         'ciConclusion': 'success', 'releaseGate': 'success',
                         'prerequisites': {key: 'accepted' for key in PREREQUISITES},
                         'triage': {'commit': self.commit, 'reviewer': 'test-reviewer', 'assessedAt': '2026-12-20T08:00:00Z', 'issues': []},
                         'reports': {}}
        for name in REPORTS:
            if name.endswith('.xml'):
                data = '<testsuite tests="1"><testcase name="fixture"/></testsuite>'
            else:
                cases = sorted(REQUIRED_JSON_CASES.get(name, {'fixture'}))
                data = json.dumps([{'case': case, 'owner': 'unit-test owner', 'status': 'passed'} for case in cases])
            path = self.root / name
            path.write_text(data, encoding='utf-8')
            self.evidence['reports'][name] = hashlib.sha256(path.read_bytes()).hexdigest()

    def validate(self):
        validate_release(self.release, self.root, self.evidence, self.commit, self.root, self.now)

    def test_complete_fixture_passes_validator_not_product_acceptance(self):
        self.validate()

    def test_candidate_must_match_develop(self):
        self.release['commit'] = 'c' * 40
        with self.assertRaises(ValueError): self.validate()

    def test_no_mutable_image_tags(self):
        self.release['images']['api'] = 'registry.example/api:latest'
        with self.assertRaises(ValueError): self.validate()

    def test_other_deployment_target_cannot_reuse_evidence(self):
        self.evidence['deployment']['apiUrl'] = 'https://other-api.example'
        with self.assertRaises(ValueError): self.validate()

    def test_replaced_model_is_rejected(self):
        (self.root / 'model.joblib').write_bytes(b'other artifact')
        with self.assertRaises(ValueError): self.validate()

    def test_ci_must_bind_model_and_images(self):
        self.evidence['model']['version'] = 'different-model'
        with self.assertRaises(ValueError): self.validate()

    def test_missing_or_failed_prerequisite_blocks_release(self):
        for value in ('missing', 'failed', 'in_progress'):
            with self.subTest(value=value):
                self.evidence['prerequisites']['PMS-237'] = value
                with self.assertRaises(ValueError): self.validate()

    def test_explicit_triage_is_required(self):
        del self.evidence['triage']
        with self.assertRaises(ValueError): self.validate()

    def test_open_blocker_or_critical_is_rejected(self):
        for severity in ('blocker', 'critical'):
            with self.subTest(severity=severity):
                self.evidence['triage']['issues'] = [{'id': 'PMS-test', 'owner': 'module-owner', 'state': 'open', 'severity': severity}]
                with self.assertRaises(ValueError): self.validate()

    def test_stale_triage_is_rejected(self):
        self.evidence['triage']['assessedAt'] = '2026-12-18T08:00:00Z'
        with self.assertRaises(ValueError): self.validate()

    def test_missing_deployed_e2e_is_not_replaced_by_build(self):
        (self.root / 'deployed-artifact-e2e.xml').unlink()
        with self.assertRaises(ValueError): self.validate()

    def test_api_only_rollback_does_not_replace_previous_product_e2e(self):
        (self.root / 'previous-deployed-artifact-e2e.xml').unlink()
        with self.assertRaises(ValueError): self.validate()

    def test_report_tampering_is_rejected(self):
        (self.root / 'api-roles.json').write_text('[]', encoding='utf-8')
        with self.assertRaises(ValueError): self.validate()

    def test_cli_records_failure_instead_of_publishing_success(self):
        report = self.root / 'preflight.json'
        completed = subprocess.run([
            sys.executable, str(Path(__file__).with_name('release_gate.py')),
            '--candidate', str(self.root / 'missing-candidate.json'), '--evidence', str(self.root / 'missing-evidence.json'),
            '--develop-sha', self.commit, '--reports-directory', str(self.root),
            '--web-url', 'https://web.example', '--api-url', 'https://api.example', '--http-url', 'http://web.example',
            '--report', str(report),
        ], capture_output=True, text=True, check=False)
        self.assertNotEqual(completed.returncode, 0)
        results = json.loads(report.read_text(encoding='utf-8'))
        self.assertEqual(results[0]['status'], 'failed')


if __name__ == '__main__':
    unittest.main()
