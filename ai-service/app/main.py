from contextlib import asynccontextmanager
from datetime import datetime, timezone

from fastapi import FastAPI, HTTPException
from fastapi.responses import JSONResponse

from app.features import FEATURE_NAMES
from app.model import ModelStore
from app.schemas import PredictDelayRequest, PredictDelayResponse

store = ModelStore()


@asynccontextmanager
async def lifespan(_: FastAPI):
    store.get()  # nạp sẵn mô hình khi khởi động; chưa có file thì /health/ready trả 503
    yield


app = FastAPI(title="Project Management AI - AI Service", version="0.2.0", lifespan=lifespan)


@app.get("/health")
def health_live():
    return {"status": "alive"}


@app.get("/health/ready")
def health_ready():
    if store.get() is None:
        return JSONResponse(status_code=503, content={"status": "not_ready", "model_loaded": False})
    return {"status": "ready", "model_loaded": True}


@app.get("/model-info")
def model_info():
    model = store.get()
    if model is None:
        raise HTTPException(status_code=503, detail="Mô hình chưa được nạp.")
    return {
        "model_version": model.version,
        "trained_at_utc": model.trained_at_utc,
        "data_source": model.data_source,
        "artifact_sha256": model.artifact_sha256,
        "feature_names": list(FEATURE_NAMES),
        "metrics": {name: value for name, value in model.metrics.items()
                    if name in {"accuracy", "recall_low", "recall_medium", "recall_high",
                                "precision_high", "macro_f1", "average_precision_high",
                                "baseline_accuracy", "baseline_recall_high", "train_rows", "test_rows"}},
    }


@app.post("/predict-delay", response_model=PredictDelayResponse)
def predict_delay(request: PredictDelayRequest) -> PredictDelayResponse:
    """Dự đoán rủi ro trễ hạn của một task. Chỉ đọc đặc trưng gửi lên, không sửa dữ liệu task."""
    model = store.get()
    if model is None:
        raise HTTPException(status_code=503, detail="Mô hình chưa sẵn sàng.")

    prediction = model.predict(request.estimated_hours, request.days_until_due, request.progress_percent)
    return PredictDelayResponse(
        risk=prediction.risk,
        probability=prediction.probability,
        model_version=model.version,
        data_source=model.data_source,
        approved_for_alerts=model.approved_for_alerts,
        predicted_at_utc=datetime.now(timezone.utc),
        top_factors=model.top_factors(request.estimated_hours, request.days_until_due, request.progress_percent),
    )
