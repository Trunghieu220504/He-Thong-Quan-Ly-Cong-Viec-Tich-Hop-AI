"""Evaluate an opt-in history model against the simulated baseline on the same holdout."""
import argparse
from collections import Counter
import csv
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
import sys

from sklearn.model_selection import train_test_split

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from app.model import DEFAULT_MODEL_PATH, RiskModel
from scripts.export_task_history import COLUMNS
from scripts.train import RISK_LEVELS, TRAIN_SEED, build, evaluate, fit_binary, save, to_matrix

MIN_PER_CLASS = 20


def read_rows(dataset: Path) -> list[dict]:
    with dataset.open(encoding="utf-8", newline="") as file:
        reader = csv.DictReader(file)
        if tuple(reader.fieldnames or ()) != COLUMNS:
            raise ValueError("Expected only the four columns written by export_task_history.py.")
        records = []
        for row in reader:
            if None in row or row["risk"] not in RISK_LEVELS or row["estimated_hours"] != "" or row["progress_percent"] != "":
                raise ValueError("Invalid history row or unexpected data.")
            records.append({"estimated_hours": None, "days_until_due": int(row["days_until_due"]),
                            "progress_percent": None, "risk": row["risk"]})
        return records


def compare(dataset: Path) -> tuple[dict, dict | None]:
    rows = read_rows(dataset)
    counts = Counter(row["risk"] for row in rows)
    report = {"data_source": "postgresql_task_history", "rows": len(rows),
              "counts": {risk: counts[risk] for risk in RISK_LEVELS}, "seed": TRAIN_SEED}
    if any(counts[risk] < MIN_PER_CLASS for risk in RISK_LEVELS):
        return {**report, "status": "insufficient_data", "minimum_per_class": MIN_PER_CLASS}, None

    train, holdout = train_test_split(rows, test_size=0.25, random_state=TRAIN_SEED,
                                     stratify=[row["risk"] for row in rows])
    baseline = build()
    baseline_scores = evaluate(RiskModel(baseline), holdout)
    x, y = to_matrix(train)
    digest = sha256(dataset.read_bytes()).hexdigest()[:12]
    candidate = {
        **baseline,
        "model_version": f"hgb-ordinal-history-1-{digest}",
        "trained_at_utc": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "models": {"ge_medium": fit_binary(x, (y >= 1).astype(int)),
                   "ge_high": fit_binary(x, (y >= 2).astype(int))},
    }
    scores = evaluate(RiskModel(candidate), holdout)
    candidate["metrics"] = {
        **scores, "data": "postgresql_task_history", "train_rows": len(train),
        "test_rows": len(holdout), "baseline_accuracy": baseline_scores["accuracy"],
        "baseline_recall_high": baseline_scores["recall_high"],
    }
    passes = all(scores[name] >= baseline_scores[name] for name in ("accuracy", "recall_high"))
    report.update(status="candidate_ready" if passes else "regression",
                  train_rows=len(train), test_rows=len(holdout),
                  simulated_model=baseline_scores, history_model=scores)
    return report, candidate if passes else None


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dataset", type=Path, required=True)
    parser.add_argument("--output", type=Path, default=ROOT / "models" / "risk_model_history.joblib")
    args = parser.parse_args()
    if args.output.resolve() in {DEFAULT_MODEL_PATH.resolve(), args.dataset.resolve()}:
        parser.error("Use a separate candidate output path.")
    if args.output.exists():
        parser.error("Use a new candidate output path so an earlier model cannot be mistaken for this run.")
    report, candidate = compare(args.dataset)
    print(json.dumps(report, indent=2))
    if candidate is None:
        return 2
    save(candidate, args.output)
    return 0


if __name__ == "__main__":
    sys.exit(main())
