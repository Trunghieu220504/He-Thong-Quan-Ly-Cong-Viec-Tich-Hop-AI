from pathlib import Path

from scripts.train_history import compare


def test_insufficient_history_reports_class_counts_without_a_candidate(tmp_path: Path):
    dataset = tmp_path / "history.csv"
    dataset.write_text("estimated_hours,days_until_due,progress_percent,risk\n,4,,low\n")
    report, candidate = compare(dataset)
    assert report["status"] == "insufficient_data"
    assert report["counts"] == {"low": 1, "medium": 0, "high": 0}
    assert candidate is None
