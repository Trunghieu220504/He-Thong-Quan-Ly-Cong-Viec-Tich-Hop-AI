import runpy
from pathlib import Path
from unittest.mock import patch

import pytest


def configure():
    namespace = runpy.run_path(str(Path(__file__).resolve().parents[1] / "conftest.py"))
    namespace["pytest_configure"](None)


def test_supplied_mode_never_trains(monkeypatch, tmp_path):
    artifact = tmp_path / "owner.joblib"
    artifact.write_bytes(b"fixture-only")
    monkeypatch.setenv("AI_TEST_MODEL_MODE", "supplied")
    monkeypatch.setenv("MODEL_PATH", str(artifact))
    monkeypatch.setenv("MODEL_VERSION", "owner-version")
    monkeypatch.setenv("MODEL_SHA256", "a" * 64)
    with patch("scripts.train.build") as train, patch("scripts.train.save") as save:
        configure()
        train.assert_not_called()
        save.assert_not_called()
    assert artifact.read_bytes() == b"fixture-only"


def test_supplied_mode_rejects_missing_artifact(monkeypatch, tmp_path):
    monkeypatch.setenv("AI_TEST_MODEL_MODE", "supplied")
    monkeypatch.setenv("MODEL_PATH", str(tmp_path / "missing.joblib"))
    monkeypatch.setenv("MODEL_VERSION", "owner-version")
    monkeypatch.setenv("MODEL_SHA256", "a" * 64)
    with pytest.raises(RuntimeError, match="training fallback is forbidden"):
        configure()


@pytest.mark.parametrize("key", ["MODEL_PATH", "MODEL_VERSION", "MODEL_SHA256"])
def test_supplied_mode_requires_all_metadata(monkeypatch, key):
    monkeypatch.setenv("AI_TEST_MODEL_MODE", "supplied")
    for name in ("MODEL_PATH", "MODEL_VERSION", "MODEL_SHA256"):
        monkeypatch.setenv(name, "fixture")
    monkeypatch.delenv(key)
    with pytest.raises(RuntimeError, match="requires"):
        configure()
