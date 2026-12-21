from collections import Counter
from datetime import timedelta
from hashlib import sha256
import json
from uuid import UUID

import pytest

from scripts import run_pms222
from scripts.export_task_snapshots import snapshot_csv
from scripts.train_snapshots import RISK_LEVELS, timestamp


def plan_file(tmp_path, duplicated=False):
    project = str(UUID(int=1))
    path = tmp_path / "plan.json"
    path.write_text(json.dumps({
        "start": "2026-01-01T00:00:00Z",
        "validation_start": "2026-03-01T00:00:00Z",
        "test_start": "2026-05-01T00:00:00Z",
        "projects": {
            "train": [project],
            "validation": [str(UUID(int=2))],
            "test": [project if duplicated else str(UUID(int=3))],
        },
    }), encoding="utf-8")
    return path


def test_plan_rejects_projects_shared_between_cohorts(tmp_path):
    with pytest.raises(ValueError, match="exactly once"):
        run_pms222.read_plan(plan_file(tmp_path, duplicated=True))


def test_insufficient_collection_reports_deficits_and_stops_after_closed_train_window(tmp_path, monkeypatch):
    plan = run_pms222.read_plan(plan_file(tmp_path))
    observed_at = plan[0] + timedelta(days=1)

    def read_snapshots(*args, **kwargs):
        return snapshot_csv([]), Counter({"missing_deadline": 3}), observed_at

    monkeypatch.setattr(run_pms222, "read_project_snapshots", read_snapshots)
    directory = tmp_path / "run"
    assert run_pms222.collect_once("unused", plan, directory) == "insufficient_data"
    report = json.loads((directory / "readiness.json").read_text(encoding="utf-8"))
    assert report["collection_counts"] == {"missing_deadline": 3}
    assert report["missing_by_split"]["train"] == {"low": 20, "medium": 20, "high": 20}
    assert not (directory / "evaluation").exists()

    observed_at = plan[1]
    assert run_pms222.collect_once("unused", plan, directory) == "collection_window_closed"


def test_completed_evaluation_freezes_input_and_reuses_result(tmp_path, monkeypatch):
    plan = run_pms222.read_plan(plan_file(tmp_path))
    raw = snapshot_csv([])
    reads = []

    def read_snapshots(*args, **kwargs):
        reads.append(True)
        return raw, Counter(), timestamp("2026-06-01T00:00:00Z")

    splits = {
        name: {"class_counts": {level: 20 for level in RISK_LEVELS}}
        for name in run_pms222.SPLITS
    }

    def check_before_training(*args, **kwargs):
        return {"dataset_sha256": sha256(raw).hexdigest(), "splits": splits}, ()

    attempts = []

    def reject_candidate(data, *args, **kwargs):
        assert data == raw
        assert (directory / "dataset" / "snapshots.csv").read_bytes() == raw
        attempts.append(True)
        if len(attempts) == 1:
            raise RuntimeError("interrupted during evaluation")
        return {"status": "validation_gate_failed", "splits": splits}, None

    monkeypatch.setattr(run_pms222, "read_project_snapshots", read_snapshots)
    monkeypatch.setattr(run_pms222, "describe_dataset", check_before_training)
    monkeypatch.setattr(run_pms222, "evaluate_candidate", reject_candidate)
    directory = tmp_path / "run"
    with pytest.raises(RuntimeError, match="interrupted"):
        run_pms222.collect_once("unused", plan, directory)
    assert run_pms222.collect_once("unused", plan, directory) == "validation_gate_failed"
    assert not (directory / "evaluation" / "risk_model.joblib").exists()
    assert run_pms222.collect_once("unused", plan, directory) == "validation_gate_failed"
    assert len(reads) == 1
    assert len(attempts) == 2

    with pytest.raises(ValueError, match="another plan"):
        run_pms222.collect_once("unused", (*plan[:-1], "different-fingerprint"), directory)
