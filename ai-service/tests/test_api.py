from hashlib import sha256

from fastapi.testclient import TestClient
import joblib

from app import main
from app.main import app
from app.model import ModelStore, model_path
from scripts.train import MODEL_VERSION

client = TestClient(app)


def test_health_ready_reports_model_loaded():
    response = client.get("/health/ready")
    assert response.status_code == 200
    assert response.json() == {"status": "ready", "model_loaded": True}


def test_predict_delay_returns_risk_probability_and_model_version():
    response = client.post(
        "/predict-delay",
        json={"task_id": "T-1", "estimated_hours": 8, "days_until_due": 3, "progress_percent": 20},
    )
    assert response.status_code == 200
    body = response.json()
    assert body["risk"] == "low"  # còn 6,4 giờ việc trong 21 giờ tới hạn
    assert 0 <= body["probability"] <= 1
    assert body["model_version"] == MODEL_VERSION
    assert body["approved_for_alerts"] is False


def test_predict_delay_accepts_empty_body():
    response = client.post("/predict-delay", json={})
    assert response.status_code == 200
    assert response.json()["risk"] == "low"  # không có hạn chót thì không thể trễ hạn


def test_predict_delay_rejects_invalid_progress():
    response = client.post("/predict-delay", json={"progress_percent": 150})
    assert response.status_code == 422


def test_predict_delay_rejects_negative_hours():
    response = client.post("/predict-delay", json={"estimated_hours": -1})
    assert response.status_code == 422


def test_without_model_file_service_is_not_ready(monkeypatch, tmp_path):
    monkeypatch.setattr(main, "store", ModelStore(tmp_path / "missing.joblib"))

    health = client.get("/health/ready")
    assert health.status_code == 503
    assert health.json() == {"status": "not_ready", "model_loaded": False}
    assert client.post("/predict-delay", json={}).status_code == 503


def test_corrupt_model_file_is_not_ready(monkeypatch, tmp_path):
    broken = tmp_path / "broken.joblib"
    broken.write_bytes(b"khong-phai-mo-hinh")
    monkeypatch.setattr(main, "store", ModelStore(broken))

    assert client.get("/health/ready").status_code == 503
    assert client.post("/predict-delay", json={}).status_code == 503


def test_scikit_learn_is_installed():
    import sklearn

    assert sklearn.__version__



def test_model_info_reports_consistent_metadata():
    response = client.get("/model-info")
    assert response.status_code == 200
    body = response.json()
    assert body["data_source"] == "simulated"
    assert body["model_version"] == MODEL_VERSION
    assert body["trained_at_utc"]
    assert len(body["artifact_sha256"]) == 64
    assert "estimated_hours" in body["feature_names"]
    assert {"accuracy", "recall_high"} <= body["metrics"].keys()
    assert client.get("/model-info").json() == body

def test_deployment_requires_verified_artifact_and_can_load_after_recovery(monkeypatch, tmp_path):
    monkeypatch.setenv("MODEL_REQUIRE_APPROVED", "1")
    target = tmp_path / "risk.joblib"
    store = ModelStore(target)
    monkeypatch.setattr(main, "store", store)
    assert client.get("/health/ready").status_code == 503

    # A synthetic fixture verifies artifact mechanics, not model quality on real data.
    fixture = joblib.load(model_path())
    joblib.dump(fixture, target)
    monkeypatch.setenv("MODEL_SHA256", sha256(target.read_bytes()).hexdigest())
    assert client.get("/health/ready").status_code == 503

    fixture["metrics"]["data"] = "test_fixture"
    fixture["evaluation"] = {"status": "candidate_ready"}
    joblib.dump(fixture, target)
    assert client.get("/health/ready").status_code == 503  # old checksum
    monkeypatch.setenv("MODEL_SHA256", sha256(target.read_bytes()).hexdigest())
    assert client.get("/health/ready").status_code == 200
    assert client.get("/model-info").json()["data_source"] == "test_fixture"
    assert client.post("/predict-delay", json={}).json()["approved_for_alerts"] is True

    restarted = ModelStore(target)
    assert restarted.get().version == store.get().version


def test_deployment_can_roll_back_when_verified_replacement_cannot_predict(monkeypatch, tmp_path):
    monkeypatch.setenv("MODEL_REQUIRE_APPROVED", "1")
    fixture = joblib.load(model_path())
    fixture["metrics"]["data"] = "test_fixture"
    fixture["evaluation"] = {"status": "candidate_ready"}
    fixture["model_version"] = "rollback-fixture-v1"
    previous = tmp_path / "previous.joblib"
    joblib.dump(fixture, previous)
    previous_sha = sha256(previous.read_bytes()).hexdigest()

    fixture["model_version"] = "rollback-fixture-v2"
    fixture["models"]["ge_high"] = None
    replacement = tmp_path / "replacement.joblib"
    joblib.dump(fixture, replacement)
    monkeypatch.setenv("MODEL_SHA256", sha256(replacement.read_bytes()).hexdigest())
    monkeypatch.setattr(main, "store", ModelStore(replacement))
    assert client.get("/health/ready").status_code == 503
    assert client.post("/predict-delay", json={}).status_code == 503

    monkeypatch.setenv("MODEL_SHA256", previous_sha)
    monkeypatch.setattr(main, "store", ModelStore(previous))
    assert client.get("/health/ready").status_code == 200
    assert client.get("/model-info").json()["artifact_sha256"] == previous_sha
    prediction = client.post("/predict-delay", json={"estimated_hours": 8, "days_until_due": 3})
    assert prediction.status_code == 200
    assert prediction.json()["model_version"] == "rollback-fixture-v1"
