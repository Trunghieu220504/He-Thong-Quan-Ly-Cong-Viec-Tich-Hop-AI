import csv
from dataclasses import replace
from datetime import datetime, timedelta, timezone
import io
from uuid import UUID

import pytest

from scripts.export_task_snapshots import TaskVersion, snapshots, task_snapshot
from scripts.train_snapshots import COLUMNS, parse_snapshots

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

    buffer = io.StringIO()
    writer = csv.writer(buffer)
    writer.writerow(COLUMNS)
    writer.writerows(rows)
    assert str(history[0].task_id) not in buffer.getvalue()
    assert str(history[0].project_id) not in buffer.getvalue()
    snapshot, = parse_snapshots(buffer.getvalue().encode())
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
    assert task_snapshot([later], START, THROUGH) == ("incomplete_history", None)
    assert task_snapshot([first, later], DUE, THROUGH) == ("no_eligible_snapshot", None)
