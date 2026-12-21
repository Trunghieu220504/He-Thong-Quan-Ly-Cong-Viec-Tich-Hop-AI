import unittest
from pathlib import Path


class WorkflowContextTests(unittest.TestCase):
    def test_failed_preflight_keeps_diagnostics_without_result_cascade(self):
        root = Path(__file__).resolve().parents[2]
        workflow = (root / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        integration = workflow.split('  integration-acceptance:', 1)[1].split('  release-gate:', 1)[0]
        self.assertIn('id: prerequisites', integration)
        self.assertIn('python tests/ci/integration_prerequisites.py', integration)
        self.assertIn("steps.prerequisites.outcome == 'success'", integration)
        self.assertIn('name: integration-acceptance-results', integration)
        self.assertLess(integration.index('python tests/ci/disposable_credentials.py'),
                        integration.index('python tests/ci/integration_prerequisites.py'))

    def test_coverage_uses_current_acceptance_artifact(self):
        root = Path(__file__).resolve().parents[2]
        workflow = (root / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        coverage = workflow.split('  acceptance-coverage:', 1)[1].split('  integration-acceptance:', 1)[0]
        self.assertIn('needs: [backend, integration-acceptance]', coverage)
        self.assertIn('actions/download-artifact@v4', coverage)
        self.assertIn('name: integration-acceptance-results', coverage)
        self.assertIn('path: artifacts/coverage-results.json', coverage)

    def test_release_evidence_producer_matches_readiness_consumer(self):
        root = Path(__file__).resolve().parents[2]
        workflow = (root / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        readiness = (root / '.github/workflows/release-readiness.yml').read_text(encoding='utf-8')
        gate = workflow.split('  release-gate:', 1)[1]
        self.assertIn('tests/release/collect_evidence.py', gate)
        self.assertIn('name: release-evidence-results', gate)
        self.assertIn('name: release-evidence-results', readiness)

    def test_risk_persistence_is_in_migration_gate(self):
        workflow = (Path(__file__).resolve().parents[2] / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        self.assertIn('--context RiskAiDbContext', workflow)
        self.assertIn('--project src/Modules/RiskAI/RiskAI.Infrastructure', workflow)

    def test_model_paths_are_initialized_at_step_runtime(self):
        workflow = (Path(__file__).resolve().parents[2] / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        self.assertNotIn('${{ runner.temp }}', workflow)
        self.assertIn('MODEL_FILE=$RUNNER_TEMP/risk_model.joblib', workflow)
        self.assertIn('MODEL_PATH=$RUNNER_TEMP/risk_model.joblib', workflow)
        self.assertLess(workflow.index('name: Set isolated model paths'),
                        workflow.index('name: Require PMS-235 dependencies'))


if __name__ == '__main__':
    unittest.main()
