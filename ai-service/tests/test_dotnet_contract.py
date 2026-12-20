"""Khoá hợp đồng giữa RiskAI .NET (HttpRiskAiClient) và ai-service.

Payload dưới đây đúng dạng JSON mà .NET gửi: snake_case, task_id là GUID dạng chuỗi,
days_until_due là số nguyên (âm khi đã quá hạn), estimated_hours có thể null.
Đổi schema ở app/schemas.py thì phải đổi cả RiskAI.Contracts.RiskAiRequest.
Response chỉ được THÊM field: .NET đọc `risk` và bỏ qua field nó chưa biết.
"""

from fastapi.testclient import TestClient

from app.main import app

client = TestClient(app)


def test_accepts_payload_sent_by_dotnet_client():
    response = client.post(
        "/predict-delay",
        json={
            "task_id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
            "estimated_hours": None,
            "days_until_due": -2,
            "progress_percent": 50,
        },
    )

    assert response.status_code == 200
    assert response.json()["risk"] in {"low", "medium", "high"}


def test_response_keeps_risk_and_only_adds_fields():
    body = client.post(
        "/predict-delay",
        json={"task_id": "3fa85f64-5717-4562-b3fc-2c963f66afa6", "estimated_hours": 12.5,
              "days_until_due": 4, "progress_percent": 40},
    ).json()

    assert set(body) == {
        "risk", "probability", "model_version", "top_factors", "data_source", "predicted_at_utc",
        "approved_for_alerts",
    }
    assert body["data_source"] == "simulated"
    assert body["approved_for_alerts"] is False
    assert body["predicted_at_utc"].endswith("Z")
    assert body["risk"] in {"low", "medium", "high"}
    assert isinstance(body["probability"], float) and 0 <= body["probability"] <= 1
    assert isinstance(body["model_version"], str) and body["model_version"]
    assert body["top_factors"]
    assert all(f["feature"] in {"estimated_hours", "days_until_due", "progress_percent"}
               and -1 <= f["impact"] <= 1 for f in body["top_factors"])
    assert body["top_factors"] == sorted(body["top_factors"], key=lambda f: (-abs(f["impact"]), f["feature"]))


def test_days_until_due_must_be_integer():
    response = client.post("/predict-delay", json={"days_until_due": 2.5})

    assert response.status_code == 422
