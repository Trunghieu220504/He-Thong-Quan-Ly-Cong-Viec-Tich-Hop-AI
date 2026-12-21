"""Export point-in-time training snapshots from approved PMS project histories."""

from __future__ import annotations

import argparse
from collections import Counter
import csv
from dataclasses import dataclass
from datetime import datetime, timedelta
import io
from itertools import groupby
import json
import os
from pathlib import Path
from typing import Iterable
from uuid import UUID

from scripts.train_snapshots import COLUMNS, timestamp

QUERY = """
SELECT task."ProjectId", task."Id", task."Version", history."Version",
       history."RecordedAtUtc", history."Status", history."DueDate",
       history."EstimatedHours", history."ProgressPercent", history."IsDeleted", project."ArchivedAt"
FROM tasks.tasks AS task
JOIN projects.projects AS project ON project."Id" = task."ProjectId"
LEFT JOIN tasks.task_history AS history
  ON task."Id" = history."TaskId" AND task."ProjectId" = history."ProjectId"
WHERE task."ProjectId" = ANY(%s)
ORDER BY task."ProjectId", task."Id", history."Version"
"""


@dataclass(frozen=True)
class TaskVersion:
    project_id: UUID
    task_id: UUID
    current_version: int
    version: int | None
    recorded_at: datetime | None
    status: str | None
    due_at: datetime | None
    estimated_hours: float | None
    progress_percent: int | None
    deleted: bool | None
    project_archived_at: datetime | None = None


def task_snapshot(
    history: list[TaskVersion], start: datetime, through: datetime, end: datetime | None = None,
):
    first = history[0]
    latest = history[-1]
    if first.version is None:
        return "no_history", None
    if latest.version != latest.current_version or any(
        item.version != number for number, item in enumerate(history, first.version)
    ) or any(left.recorded_at >= right.recorded_at for left, right in zip(history, history[1:])):
        return "incomplete_history", None

    limit = min(end, through) if end is not None else through
    archived_at = first.project_archived_at
    if archived_at is not None and archived_at <= start:
        return "project_archived", None
    missing_deadline = False
    for index, item in enumerate(history):
        if not (start <= item.recorded_at < limit and item.status in {"Todo", "InProgress"}) or item.deleted:
            continue
        if archived_at is not None and archived_at <= item.recorded_at:
            return "project_archived", None
        if item.due_at is None:
            missing_deadline = True
        elif item.due_at > item.recorded_at:
            break
    else:
        return ("missing_deadline" if missing_deadline else "no_eligible_snapshot"), None

    horizon = item.due_at + timedelta(hours=24)
    if end is not None and horizon >= end:
        return "label_crosses_split_boundary", None
    if horizon > through:
        return "insufficient_followup", None

    completed_at = None
    for later in history[index + 1:]:
        if later.recorded_at > horizon or (archived_at is not None and later.recorded_at >= archived_at):
            break
        if later.deleted or later.due_at != item.due_at:
            return "deadline_changed_or_deleted", None
        if later.status == "Done":
            completed_at = later.recorded_at
            break
    if completed_at is None and archived_at is not None and archived_at <= horizon:
        return "project_archived_before_outcome", None

    return "exported", (
        item.recorded_at.isoformat(), item.recorded_at.isoformat(), item.due_at.isoformat(),
        item.estimated_hours, item.progress_percent, completed_at.isoformat() if completed_at else None,
        horizon.isoformat(),
    )


def snapshots(
    versions: Iterable[TaskVersion], start: datetime, through: datetime,
    project_windows: dict[UUID, tuple[datetime, datetime | None]] | None = None,
):
    counts: Counter[str] = Counter()
    rows = []
    for project_number, (project_id, project) in enumerate(groupby(versions, key=lambda item: item.project_id), 1):
        window_start, window_end = project_windows[project_id] if project_windows is not None else (start, None)
        for task_number, (_, task) in enumerate(groupby(project, key=lambda item: item.task_id), 1):
            result, row = task_snapshot(list(task), window_start, through, window_end)
            counts[result] += 1
            if row is not None:
                rows.append((f"{project_number}-{task_number}", f"project-{project_number}", *row))
    return rows, counts


def snapshot_csv(rows: Iterable[tuple]) -> bytes:
    output = io.StringIO(newline="")
    writer = csv.writer(output)
    writer.writerow(COLUMNS)
    writer.writerows(rows)
    return output.getvalue().encode("utf-8")


def read_project_snapshots(
    dsn: str, project_ids: Iterable[UUID], start: datetime, through: datetime | None = None,
    project_windows: dict[UUID, tuple[datetime, datetime | None]] | None = None,
):
    import psycopg
    from psycopg import IsolationLevel

    try:
        with psycopg.connect(dsn, connect_timeout=5) as connection:
            connection.read_only = True
            connection.isolation_level = IsolationLevel.REPEATABLE_READ
            database_time = connection.execute("SELECT transaction_timestamp()").fetchone()[0]
            if through is not None and through > database_time:
                raise ValueError("--observed-through cannot be later than the database snapshot.")
            cutoff = through if through is not None else database_time
            with connection.cursor("pms_training_history") as cursor:
                cursor.execute(QUERY, (sorted(set(project_ids)),))
                rows, counts = snapshots((TaskVersion(*row) for row in cursor), start, cutoff, project_windows)
    except psycopg.Error as exc:
        state = exc.sqlstate
        if state == "42P01":
            raise ValueError("PMS history tables are missing. Check the TaskManagement and Projects migrations.") from None
        raise ValueError(f"Could not read PMS task history ({type(exc).__name__}).") from None
    return snapshot_csv(rows), counts, cutoff


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project-id", action="append", type=UUID, required=True)
    parser.add_argument("--from", dest="start", type=timestamp, required=True)
    parser.add_argument("--observed-through", type=timestamp, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.start >= args.observed_through:
        parser.error("--from must precede --observed-through.")
    if args.output.exists():
        parser.error("Use a new output file.")
    dsn = os.getenv("TASK_HISTORY_DSN")
    if not dsn:
        parser.error("Set TASK_HISTORY_DSN to an approved read-only PostgreSQL connection.")

    try:
        raw, counts, _ = read_project_snapshots(dsn, args.project_id, args.start, args.observed_through)
    except (ImportError, ValueError) as exc:
        parser.error(str(exc))

    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("xb") as file:
        file.write(raw)
    print(json.dumps({"exported": counts["exported"], "task_counts": dict(counts)}, sort_keys=True))


if __name__ == "__main__":
    main()
