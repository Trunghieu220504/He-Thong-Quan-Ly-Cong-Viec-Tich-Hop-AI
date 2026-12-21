"""Export de-identified, outcome-labelled task features from a read-only PostgreSQL connection."""

import argparse
import csv
import os
from pathlib import Path

COLUMNS = ("estimated_hours", "days_until_due", "progress_percent", "risk")
QUERY = """
WITH completed AS (
    SELECT (event."Payload"::jsonb ->> 'taskId')::uuid AS task_id,
           MAX(event."OccurredAtUtc") AS completed_at
    FROM tasks.outbox_messages AS event
    WHERE event."EventType" = 'TaskManagement.Contracts.Events.TaskStatusChangedIntegrationEvent'
      AND event."Payload"::jsonb ->> 'newStatus' = 'Done'
    GROUP BY 1
)
SELECT FLOOR(EXTRACT(EPOCH FROM (task."DueDate" - task."CreatedAt")) / 86400)::integer,
       CASE
           WHEN completed.completed_at <= task."DueDate" THEN 'low'
           WHEN completed.completed_at <= task."DueDate" + INTERVAL '24 hours' THEN 'medium'
           ELSE 'high'
       END
FROM tasks.tasks AS task
JOIN completed ON completed.task_id = task."Id"
WHERE task."Status" = 'Done' AND NOT task."IsDeleted"
  AND task."DueDate" IS NOT NULL AND completed.completed_at >= task."CreatedAt"
ORDER BY 1, 2
"""


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=Path("data/task_history.csv"))
    args = parser.parse_args()
    dsn = os.getenv("TASK_HISTORY_DSN")
    if not dsn:
        parser.error("Set TASK_HISTORY_DSN to an approved read-only PostgreSQL connection.")

    import psycopg

    with psycopg.connect(dsn, connect_timeout=5) as connection:
        connection.read_only = True
        with connection.cursor() as cursor:
            cursor.execute(QUERY)
            rows = cursor.fetchall()

    args.output.parent.mkdir(parents=True, exist_ok=True)
    # Exclusive create prevents overwriting an existing export.
    with args.output.open("x", encoding="utf-8", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(COLUMNS)
        writer.writerows((None, days, None, risk) for days, risk in rows)
    print(f"Exported {len(rows)} de-identified rows.")


if __name__ == "__main__":
    main()
