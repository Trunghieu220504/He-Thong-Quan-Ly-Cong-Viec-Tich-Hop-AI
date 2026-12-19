FROM python:3.12-slim AS base

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    MODEL_PATH=/app/models/risk_model.joblib

WORKDIR /app

COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

COPY app ./app
RUN useradd --create-home appuser && install -d -o appuser -g appuser /app/models
USER appuser

EXPOSE 8000

# /health/ready chỉ trả 200 khi mô hình đã được nạp
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://localhost:8000/health/ready')" || exit 1

CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8000"]

# Explicitly selected by local/CI Compose for disposable simulated data.
FROM base AS development
COPY scripts ./scripts
RUN python scripts/train.py --output "$MODEL_PATH"

# Mount an approved model at MODEL_PATH and pass its expected MODEL_SHA256.
FROM base AS deployment
ENV MODEL_REQUIRE_APPROVED=1
