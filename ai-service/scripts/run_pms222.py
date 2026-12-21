"""Collect approved PMS snapshots and evaluate once every split has enough outcomes."""

from __future__ import annotations

import argparse
from datetime import datetime
from hashlib import sha256
import json
import os
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from time import sleep
from uuid import UUID

import joblib

from scripts.export_task_snapshots import read_project_snapshots
from scripts.train_snapshots import describe_dataset, evaluate_candidate, missing_samples, timestamp

SPLITS = ("train", "validation", "test")
SOURCE = "pms_task_history"


def read_plan(path: Path):
    config = json.loads(path.read_text(encoding="utf-8-sig"))
    start, validation, test = (timestamp(config[key]) for key in ("start", "validation_start", "test_start"))
    if not start < validation < test:
        raise ValueError("Use strictly increasing start, validation_start and test_start timestamps.")
    project_groups = config["projects"]
    if set(project_groups) != set(SPLITS):
        raise ValueError("Provide project lists for train, validation and test.")
    windows: dict[UUID, tuple[datetime, datetime | None]] = {}
    for name, window in zip(SPLITS, ((start, validation), (validation, test), (test, None))):
        ids = project_groups[name]
        if not isinstance(ids, list) or not ids:
            raise ValueError(f"Provide a nonempty list of approved {name} project UUIDs.")
        for project in map(UUID, ids):
            if project in windows:
                raise ValueError("Each project UUID must appear exactly once in the plan.")
            windows[project] = window
    fingerprint = {
        "start": start.isoformat(), "validation_start": validation.isoformat(), "test_start": test.isoformat(),
        "projects": sorted((str(project), window[0].isoformat()) for project, window in windows.items()),
    }
    digest = sha256(json.dumps(fingerprint, sort_keys=True).encode()).hexdigest()
    return start, validation, test, windows, digest


def write_json(path: Path, report: dict) -> None:
    path.write_text(json.dumps(report, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def write_readiness(directory: Path, report: dict) -> None:
    with TemporaryDirectory(dir=directory, prefix=".pms222-") as temp:
        pending = Path(temp) / "readiness.json"
        write_json(pending, report)
        pending.replace(directory / "readiness.json")


def collect_once(dsn, plan, directory: Path) -> str:
    start, validation, test, windows, fingerprint = plan
    evaluation_dir = directory / "evaluation"
    plan_lock = directory / "plan.sha256"
    directory.mkdir(parents=True, exist_ok=True)
    try:
        with plan_lock.open("x", encoding="ascii") as file:
            file.write(fingerprint + "\n")
    except FileExistsError:
        if plan_lock.read_text(encoding="ascii").strip() != fingerprint:
            raise ValueError("This run directory belongs to another plan. Use a new directory for a new plan.")
    if evaluation_dir.exists():
        report = json.loads((evaluation_dir / "report.json").read_text(encoding="utf-8"))
        print(f"Evaluation already frozen: {evaluation_dir / 'report.json'}", flush=True)
        return report["status"]

    dataset_dir = directory / "dataset"
    if not dataset_dir.exists():
        raw, counts, observed_at = read_project_snapshots(dsn, windows, start, project_windows=windows)
        readiness, _ = describe_dataset(raw, SOURCE, validation, test)
        deficits = missing_samples(readiness)
        closed = [
            name for name, end in (("train", validation), ("validation", test))
            if observed_at >= end and any(deficits[name].values())
        ]
        readiness.update(
            plan_sha256=fingerprint, observed_through=observed_at.isoformat(), collection_counts=dict(counts),
            missing_by_split=deficits, closed_splits_with_missing_samples=closed,
        )
        if any(any(labels.values()) for labels in deficits.values()):
            readiness["status"] = "collection_window_closed" if closed else "insufficient_data"
            write_readiness(directory, readiness)
            print(f"{readiness['status']}: {directory / 'readiness.json'}", flush=True)
            print(json.dumps({"missing_by_split": deficits, "closed_splits": closed}), flush=True)
            return readiness["status"]

        readiness["status"] = "ready_to_train"
        with TemporaryDirectory(dir=directory, prefix=".pms222-") as temp:
            frozen = Path(temp) / "dataset"
            frozen.mkdir()
            (frozen / "snapshots.csv").write_bytes(raw)
            write_json(frozen / "collection.json", readiness)
            frozen.rename(dataset_dir)
        write_readiness(directory, readiness)

    frozen_raw = (dataset_dir / "snapshots.csv").read_bytes()
    frozen_collection = json.loads((dataset_dir / "collection.json").read_text(encoding="utf-8"))
    if (frozen_collection["dataset_sha256"] != sha256(frozen_raw).hexdigest()
            or frozen_collection["plan_sha256"] != fingerprint):
        raise ValueError("Frozen dataset does not match its collection record.")
    report, candidate = evaluate_candidate(frozen_raw, SOURCE, validation, test)
    report = {**frozen_collection, **report}

    with TemporaryDirectory(dir=directory, prefix=".pms222-") as temp:
        frozen = Path(temp) / "evaluation"
        frozen.mkdir()
        if candidate is not None:
            artifact = frozen / "risk_model.joblib"
            joblib.dump(candidate, artifact)
            report.update(
                model_version=candidate["model_version"], artifact_sha256=sha256(artifact.read_bytes()).hexdigest(),
            )
        write_json(frozen / "report.json", report)
        frozen.rename(evaluation_dir)
    write_readiness(directory, report)
    print(f"{report['status']}: {evaluation_dir / 'report.json'}", flush=True)
    return report["status"]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--plan", type=Path, required=True, help="JSON with project cohorts and time boundaries.")
    parser.add_argument("--run-dir", type=Path, default=Path("data/pms-222"))
    parser.add_argument("--watch-minutes", type=int, help="Recheck automatically until evaluation or a closed split.")
    args = parser.parse_args()
    if args.watch_minutes is not None and args.watch_minutes < 1:
        parser.error("--watch-minutes must be a positive integer.")
    dsn = os.getenv("TASK_HISTORY_DSN")
    if not dsn:
        parser.error("Set TASK_HISTORY_DSN to the approved, read-only PMS PostgreSQL connection.")
    try:
        plan = read_plan(args.plan)
        while True:
            status = collect_once(dsn, plan, args.run_dir)
            if status != "insufficient_data" or args.watch_minutes is None:
                return 0 if status == "candidate_ready" else 2
            sleep(args.watch_minutes * 60)
    except (OSError, ImportError, KeyError, TypeError, AttributeError, ValueError) as exc:
        parser.error(str(exc))
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
