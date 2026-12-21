import csv
from datetime import datetime, timedelta, timezone
import io

import pytest

from scripts.train_snapshots import COLUMNS, evaluate_candidate, parse_snapshots, split_snapshots


def dt(day):
    return datetime(2026, 1, 1, tzinfo=timezone.utc) + timedelta(days=day)


def row(key, project, day, outcome="low", **overrides):
    as_of = dt(day)
    due = as_of + timedelta(days=3)
    completed = {"low": due, "medium": due + timedelta(hours=2), "high": None}[outcome]
    return {
        "task_key": key, "project_key": project, "as_of": as_of,
        "deadline_recorded_at": as_of, "due_at": due, "estimated_hours": "",
        "progress_percent": "0", "completed_at": completed,
        "observed_through": due + timedelta(days=2), **overrides,
    }


def encoded(*rows):
    buf = io.StringIO()
    writer = csv.DictWriter(buf, fieldnames=COLUMNS)
    writer.writeheader()
    writer.writerows(rows)
    return buf.getvalue().encode()


def test_snapshot_features_match_runtime_and_outcome_is_used_only_for_label():
    snapshots = parse_snapshots(encoded(row("first", "p", 1, "medium"),
                                      row("second", "p", 1, "high")))
    first, second = [snapshot.features for snapshot in snapshots]
    assert first == {"estimated_hours": None, "days_until_due": 3, "progress_percent": 0, "risk": "medium"}
    assert second == {**first, "risk": "high"}


@pytest.mark.parametrize("bad", [
    {"deadline_recorded_at": dt(9)},
    {"due_at": dt(1)},
    {"completed_at": dt(0)},
    {"observed_through": dt(3)},
    {"progress_percent": "nan"},
])
def test_rejects_snapshots_that_cannot_prove_eligible_inputs_or_outcome(bad):
    with pytest.raises(ValueError, match="CSV line 2"):
        parse_snapshots(encoded(row("first", "p", 1, **bad)))


def test_task_and_project_overlap_are_rejected_and_late_labels_are_embargoed():
    with pytest.raises(ValueError, match="one snapshot per task"):
        parse_snapshots(encoded(row("same", "p", 1), row("same", "q", 11)))
    with pytest.raises(ValueError, match="Projects overlap"):
        split_snapshots(parse_snapshots(encoded(row("a", "p", 1), row("b", "p", 11))), dt(10), dt(20))

    groups = split_snapshots(parse_snapshots(encoded(
        row("test", "r", 20), row("embargo_train", "p", 8), row("valid", "q", 11),
        row("train", "p", 1), row("embargo_valid", "q", 18),
    )), dt(10), dt(20))
    assert [[snapshot.task_key for snapshot in group] for group in groups] == [["train"], ["valid"], ["test"]]


def test_missing_classes_report_counts_and_never_emit_candidate():
    report, candidate = evaluate_candidate(encoded(row("a", "p", 1)), "approved_test_fixture", dt(10), dt(20))
    assert report["status"] == "insufficient_data"
    assert report["splits"]["train"]["class_counts"] == {"low": 1}
    assert candidate is None
