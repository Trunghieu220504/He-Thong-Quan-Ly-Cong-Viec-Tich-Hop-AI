"""Export point-in-time training snapshots from approved PMS project histories."""

from __future__ import annotations

import argparse
from collections import Counter
import csv
from dataclasses import dataclass
from datetime import datetime, timedelta
from itertools import groupby
import json
import os
from pathlib import Path
from typing import Iterable
from uuid import UUID

from scripts.train_snapshots import COLUMNS, timestamp

QUERY = """
SELECT history."ProjectId", history."TaskId", task."Version", history."Version",
       history."RecordedAtUtc", history."Status", history."DueDate",
       history."EstimatedHours", history."ProgressPercent", history."IsDeleted"
FROM tasks.task_history AS history
JOIN tasks.tasks AS task
  ON task."Id" = history."TaskId" AND task."ProjectId" = history."ProjectId"
WHERE history."ProjectId" = ANY(%s)
ORDER BY history."ProjectId", history."TaskId", history."Version"
"""


@dataclass(frozen=True)
class TaskVersion:
    project_id: UUID
    task_id: UUID
    current_version: int
    version: int
    recorded_at: datetime
    status: str
    due_at: datetime | None
    estimated_hours: float | None
    progress_percent: int
    deleted: bool


def task_snapshot(history: list[TaskVersion], start: datetime, through: datetime):
    latest = history[-1]
    if len(history) != latest.current_version or any(
        item.version != number for number, item in enumerate(history, 1)
    ) or any(left.recorded_at >= right.recorded_at for left, right in zip(history, history[1:])):
        return "incomplete_history", None

    for index, item in enumerate(history):
        if (start <= item.recorded_at < through and item.status in {"Todo", "InProgress"}
                and not item.deleted and item.due_at is not None and item.due_at > item.recorded_at):
            break
    else:
        return "no_eligible_snapshot", None

    horizon = item.due_at + timedelta(hours=24)
    if horizon > through:
        return "insufficient_followup", None

    completed_at = None
    for later in history[index + 1:]:
        if later.recorded_at > horizon:
            break
        if later.deleted or later.due_at != item.due_at:
            return "deadline_changed_or_deleted", None
        if later.status == "Done":
            completed_at = later.recorded_at
            break

    return "exported", (
        item.recorded_at.isoformat(), item.recorded_at.isoformat(), item.due_at.isoformat(),
        item.estimated_hours, item.progress_percent, completed_at.isoformat() if completed_at else None,
        horizon.isoformat(),
    )


def snapshots(versions: Iterable[TaskVersion], start: datetime, through: datetime):
    counts: Counter[str] = Counter()
    rows = []
    for project_number, (_, project) in enumerate(groupby(versions, key=lambda item: item.project_id), 1):
        for task_number, (_, task) in enumerate(groupby(project, key=lambda item: item.task_id), 1):
            result, row = task_snapshot(list(task), start, through)
            counts[result] += 1
            if row is not None:
                rows.append((f"{project_number}-{task_number}", f"project-{project_number}", *row))
    return rows, counts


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

    import psycopg
    from psycopg import IsolationLevel

    try:
        with psycopg.connect(dsn, connect_timeout=5) as connection:
            connection.read_only = True
            connection.isolation_level = IsolationLevel.REPEATABLE_READ
            if args.observed_through > connection.execute("SELECT transaction_timestamp()").fetchone()[0]:
                parser.error("--observed-through cannot be later than the database snapshot.")
            with connection.cursor("pms_training_history") as cursor:
                cursor.execute(QUERY, (sorted(set(args.project_id)),))
                rows, counts = snapshots((TaskVersion(*row) for row in cursor), args.start, args.observed_through)
    except psycopg.Error as exc:
        parser.error(f"Could not read PMS task history ({type(exc).__name__}).")

    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("x", encoding="utf-8", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(COLUMNS)
        writer.writerows(rows)
    print(json.dumps({"exported": len(rows), "task_counts": dict(counts)}, sort_keys=True))


if __name__ == "__main__":
    main()
