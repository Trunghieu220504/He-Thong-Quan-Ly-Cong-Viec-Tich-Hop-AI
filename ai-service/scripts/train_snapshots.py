"""Train and compare a candidate on an approved, point-in-time task snapshot export."""
from __future__ import annotations

import argparse
from collections import Counter
import csv
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from hashlib import sha256
import io
import joblib
import json
import math
from pathlib import Path
import sys

import numpy as np
from sklearn.metrics import average_precision_score, confusion_matrix, f1_score

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from app.features import FEATURE_NAMES
from app.model import DEFAULT_MODEL_PATH, RiskModel
from scripts.train import RISK_LEVELS, TRAIN_SEED, build, fit_binary, to_matrix

COLUMNS = (
    "task_key", "project_key", "as_of", "deadline_recorded_at", "due_at",
    "estimated_hours", "progress_percent", "completed_at", "observed_through",
)
MIN_PER_CLASS = 20
MIN_HIGH_PRECISION = 0.60
MIN_HIGH_RECALL = 0.80
THRESHOLDS = (0.20, 0.30, 0.40, 0.50, 0.60, 0.70, 0.80)


def timestamp(value: str) -> datetime:
    result = datetime.fromisoformat(value)
    if result.utcoffset() is None:
        raise ValueError("Timestamps must include a UTC offset.")
    return result.astimezone(timezone.utc)


def optional_number(value: str, maximum: float) -> float | None:
    if value == "":
        return None
    number = float(value)
    if not math.isfinite(number) or not 0 <= number <= maximum:
        raise ValueError("Feature value is outside the runtime range.")
    return number


@dataclass(frozen=True)
class Snapshot:
    task_key: str
    project_key: str
    as_of: datetime
    label_available_at: datetime
    features: dict


def parse_snapshots(raw: bytes) -> list[Snapshot]:
    reader = csv.DictReader(io.StringIO(raw.decode("utf-8-sig"), newline=""))
    if tuple(reader.fieldnames or ()) != COLUMNS:
        raise ValueError("Expected the point-in-time export schema. Legacy history CSV is ineligible.")
    snapshots = []
    task_keys = set()
    for row in reader:
        try:
            if None in row or any(value is None for value in row.values()):
                raise ValueError("Row does not match the snapshot schema.")
            task_key, project_key = row["task_key"].strip(), row["project_key"].strip()
            if not task_key or not project_key or task_key in task_keys:
                raise ValueError("Expected exactly one snapshot per task and nonempty project keys.")
            as_of = timestamp(row["as_of"])
            deadline_observed = timestamp(row["deadline_recorded_at"])
            due = timestamp(row["due_at"])
            observed_through = timestamp(row["observed_through"])
            done = timestamp(row["completed_at"]) if row["completed_at"] else None
            horizon = due + timedelta(hours=24)
            if deadline_observed > as_of or as_of >= due:
                raise ValueError("A future deadline must already be known at as_of.")
            if observed_through < horizon or (done and not as_of < done <= observed_through):
                raise ValueError("Outcome follow-up is incomplete or the task was not open at as_of.")
            risk = "high"
            if done and done <= horizon:
                risk = "low" if done <= due else "medium"
            features = {
                "estimated_hours": optional_number(row["estimated_hours"], 1000),
                "days_until_due": math.floor((due - as_of).total_seconds() / 86400),
                "progress_percent": optional_number(row["progress_percent"], 100),
                "risk": risk,
            }
            snapshots.append(Snapshot(task_key, project_key, as_of, horizon, features))
            task_keys.add(task_key)
        except (ValueError, OverflowError) as exc:
            raise ValueError(f"Invalid snapshot at CSV line {reader.line_num}: {exc}") from exc
    return snapshots


def split_snapshots(rows: list[Snapshot], validation_start: datetime, test_start: datetime):
    if validation_start >= test_start:
        raise ValueError("validation-start must precede test-start.")
    train, validation, test = [], [], []
    for row in sorted(rows, key=lambda item: (item.as_of, item.task_key)):
        if row.as_of >= test_start:
            test.append(row)
        elif row.as_of >= validation_start:
            if row.label_available_at < test_start:
                validation.append(row)
        elif row.label_available_at < validation_start:
            train.append(row)

    project_sets = [{row.project_key for row in split} for split in (train, validation, test)]
    if any(a & b for a, b in ((project_sets[0], project_sets[1]),
                              (project_sets[0], project_sets[2]),
                              (project_sets[1], project_sets[2]))):
        raise ValueError("Projects overlap across time splits. Supply disjoint project cohorts.")
    return train, validation, test


def rate_with_interval(successes: int, total: int) -> dict:
    if not total:
        return {"value": 0.0, "n": 0, "wilson_95": None}
    p, z = successes / total, 1.95996398454
    denominator = 1 + z**2 / total
    center = (p + z**2 / (2 * total)) / denominator
    margin = z * math.sqrt(p * (1 - p) / total + z**2 / (4 * total**2)) / denominator
    return {"value": p, "n": total, "wilson_95": [max(0, center - margin), min(1, center + margin)]}


def metrics(labels, medium, high, threshold: float) -> dict:
    predictions = np.where(high >= threshold, 2, np.where(medium >= 0.5, 1, 0))
    cm = confusion_matrix(labels, predictions, labels=[0, 1, 2])
    correct_high = int(cm[2, 2])
    high_labels = labels == 2
    return {
        "samples": len(labels),
        "confusion_matrix": cm.tolist(),
        "accuracy": rate_with_interval(int(np.sum(labels == predictions)), len(labels)),
        "macro_f1": float(f1_score(labels, predictions, labels=[0, 1, 2], average="macro", zero_division=0)),
        "precision_high": rate_with_interval(correct_high, int(cm[:, 2].sum())),
        "recall_high": rate_with_interval(correct_high, int(cm[2, :].sum())),
        "average_precision_high": (
            float(average_precision_score(high_labels, high)) if 0 < int(high_labels.sum()) < len(labels) else None
        ),
    }


def candidates_pass_minimum(scores: dict) -> bool:
    return (scores["precision_high"]["value"] >= MIN_HIGH_PRECISION
            and scores["recall_high"]["value"] >= MIN_HIGH_RECALL)


def describe_dataset(raw: bytes, source: str, validation_start: datetime, test_start: datetime):
    rows = parse_snapshots(raw)
    train, validation, test = split_snapshots(rows, validation_start, test_start)
    splits = {
        name: {"samples": len(group), "projects": len({row.project_key for row in group}),
               "class_counts": dict(Counter(row.features["risk"] for row in group))}
        for name, group in (("train", train), ("validation", validation), ("test", test))
    }
    digest = sha256(raw).hexdigest()
    report = {
        "data_source": source, "dataset_sha256": digest, "columns": list(COLUMNS),
        "feature_names": list(FEATURE_NAMES), "label_order": list(RISK_LEVELS), "seed": TRAIN_SEED,
        "validation_start": validation_start.isoformat(), "test_start": test_start.isoformat(),
        "splits": splits, "embargoed_rows": len(rows) - len(train) - len(validation) - len(test),
        "minimum_per_class_per_split": MIN_PER_CLASS,
        "high_precision_minimum": MIN_HIGH_PRECISION, "high_recall_minimum": MIN_HIGH_RECALL,
        "interval_assumption": "Wilson intervals treat task outcomes as independent; within-project correlation may widen uncertainty.",
    }
    return report, (train, validation, test)


def missing_samples(report: dict) -> dict:
    return {
        name: {
            level: max(0, MIN_PER_CLASS - split["class_counts"].get(level, 0)) for level in RISK_LEVELS
        }
        for name, split in report["splits"].items()
    }


def evaluate_candidate(raw: bytes, source: str, validation_start: datetime, test_start: datetime):
    report, (train, validation, test) = describe_dataset(raw, source, validation_start, test_start)
    if any(any(counts.values()) for counts in missing_samples(report).values()):
        return {**report, "status": "insufficient_data"}, None

    baseline = build()
    train_x, train_y = to_matrix([row.features for row in train])
    candidate = {
        **baseline,
        "model_version": f"hgb-ordinal-snapshot-1-{report['dataset_sha256'][:12]}",
        "trained_at_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "models": {"ge_medium": fit_binary(train_x, (train_y >= 1).astype(int)),
                   "ge_high": fit_binary(train_x, (train_y >= 2).astype(int))},
    }
    model = RiskModel(candidate)
    validation_x, validation_y = to_matrix([row.features for row in validation])
    medium, high = model.cumulative_probabilities(validation_x)
    ranked = [(t, metrics(validation_y, medium, high, t)) for t in THRESHOLDS]
    qualifying = [(t, scores) for t, scores in ranked if candidates_pass_minimum(scores)]
    if not qualifying:
        return {**report, "status": "validation_gate_failed", "validation_scores": dict(ranked)}, None

    threshold, validation_scores = max(qualifying, key=lambda item: (item[1]["macro_f1"], item[0]))
    test_x, test_y = to_matrix([row.features for row in test])
    baseline_scores = metrics(test_y, *RiskModel(baseline).cumulative_probabilities(test_x), 0.5)
    candidate_scores = metrics(test_y, *model.cumulative_probabilities(test_x), threshold)
    passes = (candidates_pass_minimum(candidate_scores)
              and all(candidate_scores[name]["value"] >= baseline_scores[name]["value"]
                      for name in ("accuracy", "precision_high", "recall_high"))
              and candidate_scores["macro_f1"] >= baseline_scores["macro_f1"])
    report.update(status="candidate_ready" if passes else "test_gate_failed", high_threshold=threshold,
                  validation=validation_scores, baseline=baseline_scores, candidate=candidate_scores)
    candidate["high_threshold"] = threshold
    candidate["evaluation"] = report
    candidate["metrics"] = {
        "data": source, "train_rows": len(train), "test_rows": len(test),
        "accuracy": candidate_scores["accuracy"]["value"],
        "recall_high": candidate_scores["recall_high"]["value"],
        "precision_high": candidate_scores["precision_high"]["value"],
        "macro_f1": candidate_scores["macro_f1"],
        "average_precision_high": candidate_scores["average_precision_high"],
        "baseline_accuracy": baseline_scores["accuracy"]["value"],
        "baseline_recall_high": baseline_scores["recall_high"]["value"],
    }
    return report, candidate if passes else None


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dataset", required=True, type=Path)
    parser.add_argument("--source", required=True, help="Approved snapshot source identifier, kept in model metadata.")
    parser.add_argument("--validation-start", required=True, type=timestamp)
    parser.add_argument("--test-start", required=True, type=timestamp)
    parser.add_argument("--report", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    allowed = set("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-")
    if not args.source or len(args.source) > 80 or set(args.source) - allowed or args.source == "simulated":
        parser.error("Provide an approved source identifier (letters, digits, hyphen and underscore).")
    paths = {p.resolve() for p in (args.dataset, args.report, args.output, DEFAULT_MODEL_PATH)}
    if len(paths) != 4 or args.report.exists() or args.output.exists():
        parser.error("Use distinct new report and candidate paths, separate from the dataset and baseline.")
    try:
        report, candidate = evaluate_candidate(
            args.dataset.read_bytes(), args.source, args.validation_start, args.test_start
        )
    except ValueError as exc:
        parser.error(str(exc))
    args.report.parent.mkdir(parents=True, exist_ok=True)
    with args.report.open("x", encoding="utf-8") as file:
        json.dump(report, file, indent=2)
        file.write("\n")
    print(f"{report['status']}: {args.report}")
    if candidate is None:
        return 2
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("xb") as file:
        joblib.dump(candidate, file)
    return 0


if __name__ == "__main__":
    sys.exit(main())
