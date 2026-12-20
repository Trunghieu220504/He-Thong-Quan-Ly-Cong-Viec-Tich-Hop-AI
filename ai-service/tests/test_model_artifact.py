import hashlib
from unittest.mock import patch

from app.model import ModelStore


def test_wrong_hash_is_rejected_before_deserialization(monkeypatch, tmp_path):
    artifact = tmp_path / "model.joblib"
    artifact.write_bytes(b"untrusted bytes")
    monkeypatch.setenv("MODEL_VERSION", "owner-supplied-version")
    monkeypatch.setenv("MODEL_SHA256", "0" * 64)
    with patch("app.model.joblib.load") as load:
        assert ModelStore(artifact).get() is None
        load.assert_not_called()


def test_partial_metadata_is_rejected(monkeypatch, tmp_path):
    artifact = tmp_path / "model.joblib"
    artifact.write_bytes(b"test")
    monkeypatch.setenv("MODEL_VERSION", "owner-supplied-version")
    monkeypatch.delenv("MODEL_SHA256", raising=False)
    with patch("app.model.joblib.load") as load:
        assert ModelStore(artifact).get() is None
        load.assert_not_called()


def test_version_mismatch_is_not_ready(monkeypatch, tmp_path):
    artifact = tmp_path / "model.joblib"
    artifact.write_bytes(b"test fixture")
    monkeypatch.setenv("MODEL_VERSION", "expected-version")
    monkeypatch.setenv("MODEL_SHA256", hashlib.sha256(artifact.read_bytes()).hexdigest())
    with patch("app.model.joblib.load"), patch("app.model.RiskModel") as model:
        model.return_value.version = "different-version"
        assert ModelStore(artifact).get() is None


def test_matching_metadata_loads_model(monkeypatch, tmp_path):
    artifact = tmp_path / "model.joblib"
    artifact.write_bytes(b"test fixture")
    monkeypatch.setenv("MODEL_VERSION", "expected-version")
    monkeypatch.setenv("MODEL_SHA256", hashlib.sha256(artifact.read_bytes()).hexdigest())
    with patch("app.model.joblib.load"), patch("app.model.RiskModel") as model:
        model.return_value.version = "expected-version"
        assert ModelStore(artifact).get() is model.return_value
