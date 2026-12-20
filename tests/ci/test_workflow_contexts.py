import unittest
from pathlib import Path


class WorkflowContextTests(unittest.TestCase):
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
