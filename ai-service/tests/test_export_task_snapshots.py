from dataclasses import replace
from datetime import datetime, timedelta, timezone
from uuid import UUID

import pytest

from scripts.export_task_snapshots import TaskVersion, snapshot_csv, snapshots, task_snapshot
from scripts.train_snapshots import parse_snapshots

START = datetime(2026, 1, 1, tzinfo=timezone.utc)
DUE = START + timedelta(days=3)
THROUGH = DUE + timedelta(days=2)


def versions(completed_at):
    first = TaskVersion(UUID(int=100), UUID(int=101), 2, 1, START, "Todo", DUE, None, 10, False)
    last = replace(first, version=2, recorded_at=completed_at, status="Done", estimated_hours=40,
                   progress_percent=100)
    return first, last


@pytest.mark.parametrize(("hours_after_due", "label"), [(0, "low"), (24, "medium"), (25, "high")])
def test_writes_trainer_format_and_keeps_features_from_the_open_version(hours_after_due, label):
    history = versions(DUE + timedelta(hours=hours_after_due))
    rows, counts = snapshots(history, START, THROUGH)
    assert counts == {"exported": 1}

    encoded = snapshot_csv(rows)
    assert str(history[0].task_id).encode() not in encoded
    assert str(history[0].project_id).encode() not in encoded
    snapshot, = parse_snapshots(encoded)
    assert snapshot.features == {
        "estimated_hours": None, "days_until_due": 3, "progress_percent": 10, "risk": label,
    }


def test_open_task_with_observed_outcome_can_be_labelled_high():
    first, _ = versions(DUE)
    reason, sample = task_snapshot([replace(first, current_version=1)], START, THROUGH)
    assert reason == "exported"
    assert sample[-2:] == (None, (DUE + timedelta(days=1)).isoformat())


@pytest.mark.parametrize("change", [{"due_at": DUE + timedelta(days=5)}, {"deleted": True}])
def test_censors_deadline_change_and_deletion_before_the_outcome(change):
    first, later = versions(DUE)
    assert task_snapshot([first, replace(later, **change)], START, THROUGH) == (
        "deadline_changed_or_deleted", None,
    )


def test_does_not_label_an_unobserved_outcome_or_use_incomplete_version_history():
    first, later = versions(DUE)
    assert task_snapshot([first, later], START, DUE) == ("insufficient_followup", None)
    assert task_snapshot([first], START, THROUGH) == ("incomplete_history", None)
    assert task_snapshot([later], START, THROUGH) == ("no_eligible_snapshot", None)
    assert task_snapshot([first, later], DUE, THROUGH) == ("no_eligible_snapshot", None)


def test_uses_contiguous_post_migration_history_without_inventing_older_versions():
    first, later = versions(DUE)
    history = [replace(item, version=item.version + 5, current_version=7) for item in (first, later)]
    assert task_snapshot(history, START, THROUGH)[0] == "exported"
    history[1] = replace(history[1], version=8, current_version=8)
    assert task_snapshot(history, START, THROUGH) == ("incomplete_history", None)


def test_counts_missing_history_and_missing_deadline():
    first, _ = versions(DUE)
    empty = replace(first, version=None, recorded_at=None, status=None)
    undated = replace(first, current_version=1, due_at=None)
    assert task_snapshot([empty], START, THROUGH) == ("no_history", None)
    assert task_snapshot([undated], START, THROUGH) == ("missing_deadline", None)


def test_excludes_label_after_cohort_boundary_and_censors_project_archive():
    first, later = versions(DUE)
    rows, counts = snapshots((first, later), START, THROUGH, {first.project_id: (START, DUE + timedelta(days=1))})
    assert rows == []
    assert counts == {"label_crosses_split_boundary": 1}

    archive_before_completion = DUE - timedelta(days=1)
    archived = [replace(item, project_archived_at=archive_before_completion) for item in (first, later)]
    assert task_snapshot(archived, START, THROUGH) == ("project_archived_before_outcome", None)

    archive_after_completion = DUE + timedelta(hours=1)
    archived = [replace(item, project_archived_at=archive_after_completion) for item in (first, later)]
    assert task_snapshot(archived, START, THROUGH)[0] == "exported"
