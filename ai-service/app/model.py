"""Nạp mô hình đã huấn luyện và dự đoán mức rủi ro.

File mô hình (joblib) do scripts/train.py tạo, gồm hai bộ phân loại nhị phân HistGradientBoosting
có ràng buộc đơn điệu: P(rủi ro >= medium) và P(rủi ro >= high). Mức rủi ro là mức "trung vị" của
phân phối dự đoán, nên chắc chắn đơn điệu theo từng đặc trưng (gần hạn hơn / tiến độ thấp hơn /
nhiều giờ hơn thì rủi ro không giảm).

Chỉ nạp file mô hình do chính scripts/train.py tạo ra: joblib dùng pickle, không nạp file lạ.
"""

from __future__ import annotations

import logging
import os
import threading
from dataclasses import dataclass
from datetime import datetime, timedelta
from hashlib import file_digest
from pathlib import Path

import joblib
import numpy as np
import sklearn

from app.features import FEATURE_NAMES, build_features

logger = logging.getLogger(__name__)

MODEL_FORMAT = 1
DEFAULT_MODEL_PATH = Path(__file__).resolve().parents[1] / "models" / "risk_model.joblib"


def model_path() -> Path:
    """Đường dẫn file mô hình: biến môi trường MODEL_PATH, mặc định ai-service/models/risk_model.joblib."""
    return Path(os.environ.get("MODEL_PATH") or DEFAULT_MODEL_PATH)


@dataclass(frozen=True)
class Prediction:
    risk: str
    probability: float


class RiskModel:
    def __init__(self, payload: dict) -> None:
        if payload.get("format") != MODEL_FORMAT:
            raise ValueError(f"File mô hình có format {payload.get('format')!r}, cần {MODEL_FORMAT}.")
        if tuple(payload.get("feature_names", ())) != FEATURE_NAMES:
            raise ValueError("Danh sách đặc trưng trong file mô hình khác app/features.py; hãy train lại.")
        self.version: str = payload["model_version"]
        self.metrics: dict = payload.get("metrics", {})
        self.trained_at_utc: str | None = payload.get("trained_at_utc")
        self.data_source: str = self.metrics.get("data", "unknown")
        self.artifact_sha256: str | None = None
        self.approved_for_alerts = False
        self.high_threshold = float(payload.get("high_threshold", 0.5))
        if not 0 < self.high_threshold < 1:
            raise ValueError("Ngưỡng rủi ro cao không hợp lệ.")
        self._ge_medium = payload["models"]["ge_medium"]
        self._ge_high = payload["models"]["ge_high"]

    def cumulative_probabilities(self, rows: list[list[float]] | np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        x = np.asarray(rows, dtype=float)
        p_medium = self._ge_medium.predict_proba(x)[:, 1]
        return p_medium, np.minimum(self._ge_high.predict_proba(x)[:, 1], p_medium)

    def validate_for_deployment(self) -> None:
        if not isinstance(self.version, str) or not self.version.strip():
            raise ValueError("Gói mô hình thiếu phiên bản.")
        if (not isinstance(self.data_source, str) or not self.data_source.strip()
                or self.data_source.strip().lower() in {"simulated", "unknown"}):
            raise ValueError("Gói mô hình thiếu nguồn dữ liệu thật.")
        if not self.trained_at_utc or datetime.fromisoformat(self.trained_at_utc).utcoffset() != timedelta(0):
            raise ValueError("Gói mô hình thiếu thời điểm huấn luyện hợp lệ theo UTC.")

        # Exercise both estimators with the runtime feature layout before declaring readiness.
        features = np.asarray([build_features(None, None, None)], dtype=float)
        for estimator in (self._ge_medium, self._ge_high):
            if tuple(getattr(estimator, "classes_", ())) != (0, 1):
                raise ValueError("Bộ phân loại phải dự đoán hai lớp 0 và 1 theo đúng thứ tự.")
            probabilities = np.asarray(estimator.predict_proba(features), dtype=float)
            if (probabilities.shape != (1, 2) or not np.all((probabilities >= 0) & (probabilities <= 1))
                    or not np.isclose(probabilities.sum(), 1.0)):
                raise ValueError("Bộ phân loại trả xác suất không hợp lệ.")

    def predict_many(self, rows: list[list[float]]) -> list[Prediction]:
        p_medium, p_high = self.cumulative_probabilities(rows)

        results = []
        for medium, high in zip(p_medium, p_high):
            probabilities = {"low": 1.0 - medium, "medium": medium - high, "high": high}
            risk = "high" if high >= self.high_threshold else "medium" if medium >= 0.5 else "low"
            results.append(Prediction(risk=risk, probability=round(float(probabilities[risk]), 4)))
        return results

    def predict(
        self,
        estimated_hours: float | None,
        days_until_due: int | None,
        progress_percent: float | None,
    ) -> Prediction:
        return self.predict_many([build_features(estimated_hours, days_until_due, progress_percent)])[0]


    def top_factors(
        self, estimated_hours: float | None, days_until_due: int | None, progress_percent: float | None
    ) -> list[dict]:
        """Compare expected ordinal risk against one reference value at a time."""
        values = [estimated_hours, days_until_due, progress_percent]
        references = [8.0, 7, 50.0]
        indexes = [i for i, value in enumerate(values) if value is not None and value != references[i]]
        if not indexes:
            return []
        rows = [build_features(*values)]
        for i in indexes:
            counterfactual = values.copy()
            counterfactual[i] = references[i]
            rows.append(build_features(*counterfactual))
        medium, high = self.cumulative_probabilities(rows)
        scores = (medium + high) / 2
        factors = [
            {"feature": FEATURE_NAMES[i], "impact": round(float(scores[0] - score), 4)}
            for i, score in zip(indexes, scores[1:])
        ]
        return sorted((factor for factor in factors if factor["impact"]),
                      key=lambda factor: (-abs(factor["impact"]), factor["feature"]))


class ModelStore:
    """Giữ mô hình đã nạp. Chưa có file thì lần gọi sau thử nạp lại, nên train xong không cần khởi động lại."""

    def __init__(self, path: Path | None = None) -> None:
        self._path = path
        self._model: RiskModel | None = None
        self._lock = threading.Lock()

    def get(self) -> RiskModel | None:
        if self._model is not None:
            return self._model
        with self._lock:
            if self._model is None:
                self._model = self._load()
            return self._model

    def _load(self) -> RiskModel | None:
        path = self._path or model_path()
        if not path.is_file():
            logger.warning("Chưa có file mô hình tại %s.", path)
            return None
        try:
            require_approved = os.getenv("MODEL_REQUIRE_APPROVED") == "1"
            expected_sha = os.getenv("MODEL_SHA256", "").strip().lower()
            expected_version = os.getenv("MODEL_VERSION", "").strip()
            if expected_version and not expected_sha:
                raise ValueError("MODEL_VERSION requires MODEL_SHA256")
            if require_approved and not expected_sha:
                raise ValueError("MODEL_SHA256 là bắt buộc cho môi trường triển khai.")
            with path.open("rb") as artifact:
                digest = file_digest(artifact, "sha256").hexdigest()
                if expected_sha and digest != expected_sha:
                    raise ValueError("Mã băm gói mô hình không khớp.")
                artifact.seek(0)
                payload = joblib.load(artifact)
            if require_approved:
                if payload.get("evaluation", {}).get("status") != "candidate_ready":
                    raise ValueError("Gói mô hình chưa đạt cổng đánh giá.")
                if payload.get("sklearn_version") != sklearn.__version__:
                    raise ValueError("Phiên bản scikit-learn của gói không khớp runtime.")
            model = RiskModel(payload)
            if expected_version and model.version != expected_version:
                raise ValueError("Model version does not match MODEL_VERSION")
            if require_approved:
                model.validate_for_deployment()
                model.approved_for_alerts = True
            model.artifact_sha256 = digest
        except Exception:  # file hỏng hoặc khác phiên bản -> coi như chưa sẵn sàng, không làm sập service
            logger.exception("Không nạp được mô hình từ %s", path)
            return None
        logger.info("Đã nạp mô hình %s từ %s", model.version, path)
        return model
