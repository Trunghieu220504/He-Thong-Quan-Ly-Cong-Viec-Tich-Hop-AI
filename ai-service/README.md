# ai-service — dự đoán rủi ro trễ hạn của task

FastAPI service được module RiskAI (.NET) gọi qua `POST /predict-delay`. Service chỉ đọc đặc trưng được gửi lên, không đọc hay sửa dữ liệu task.

> **Lưu ý: mô hình được huấn luyện trên dữ liệu MÔ PHỎNG.**
> Nhãn huấn luyện do quy tắc trong `scripts/generate_dataset.py` gán ra (hàm `risk_by_rule`), cộng 5% nhiễu.
> Độ chính xác bên dưới chỉ cho biết mô hình học lại quy tắc đó tốt đến đâu, **không** phải độ chính xác khi dự đoán dự án thật.
> Không trình bày kết quả này như "dự đoán chính xác". Kế hoạch: huấn luyện lại bằng dữ liệu thật xuất từ DB ở Tuần 6.

## API

`POST /predict-delay` — request giữ nguyên contract Tuần 4 (snake_case); trường nào thiếu cũng được:

```json
{ "task_id": "3fa85f64-...", "estimated_hours": 12.5, "days_until_due": 3, "progress_percent": 40 }
```

Response (chỉ thêm field so với Tuần 4; .NET bỏ qua field chưa dùng):

```json
{ "risk": "low", "probability": 0.9556, "model_version": "hgb-ordinal-sim-1" }
```

- `risk`: `low` | `medium` | `high`
- `probability`: xác suất (0..1) mô hình gán cho mức `risk` trả về
- `model_version`: hậu tố `sim` = huấn luyện trên dữ liệu mô phỏng

`GET /health/ready` — `200 {"status": "ready", "model_loaded": true}` chỉ khi đã nạp được mô hình; chưa có hoặc hỏng file mô hình thì `503 {"status": "not_ready", "model_loaded": false}`, và `/predict-delay` cũng trả 503 (RiskAI .NET chuyển thành 503 cho web).

## Mô hình

| Thành phần | Mô tả |
|---|---|
| Đặc trưng (`app/features.py`) | `estimated_hours`, `days_until_due`, `progress_percent`, `remaining_hours` = giờ ước tính × (1 − tiến độ), `pressure` = giờ còn phải làm / giờ còn lại tới hạn (6 giờ/ngày). Thiếu giờ ước tính thì tính 8 giờ; giá trị thiếu khác là NaN |
| Quy tắc gán nhãn (mô phỏng) | đã xong → low; không có hạn → low; quá hạn → high; `pressure` ≥ 1,0 → high, ≥ 0,4 → medium, còn lại → low |
| Dữ liệu | 6.000 task huấn luyện (seed 42), 2.000 task kiểm tra cố định (seed 2026), sinh lại y hệt mỗi lần |
| Thuật toán | Hai `HistGradientBoostingClassifier` cho P(rủi ro ≥ medium) và P(rủi ro ≥ high), có ràng buộc đơn điệu: gần hạn hơn, tiến độ thấp hơn hoặc nhiều giờ hơn thì rủi ro không giảm |
| Cổng chất lượng | trên tập kiểm tra cố định: accuracy ≥ 0,90; recall `high` ≥ 0,90; recall `medium` ≥ 0,60 (khai báo ở `QUALITY_GATES` trong `scripts/train.py`) |

File mô hình (`models/risk_model.joblib`) và dữ liệu (`data/`) **không commit**: sinh lại được bằng script, seed cố định. Chỉ nạp file mô hình do quy trình huấn luyện tin cậy tạo (joblib dùng pickle).

## Chạy trên máy

```bash
cd ai-service
python -m pip install -r requirements.txt -r requirements-dev.txt
python scripts/train.py                      # huấn luyện + kiểm cổng chất lượng -> models/risk_model.joblib
python -m uvicorn app.main:app --port 8000
```

- `python scripts/generate_dataset.py` ghi dữ liệu mô phỏng ra `data/simulated_tasks.csv` để xem.
- Biến môi trường `MODEL_PATH` đổi đường dẫn file mô hình.

## Test

```bash
cd ai-service
python -m pytest
```

`conftest.py` luôn huấn luyện một mô hình mới vào thư mục tạm trước khi chạy test, nên test chạy được khi chưa có `models/` và luôn kiểm đúng code hiện tại. Gồm:

- `tests/test_model_quality.py`: cổng chất lượng; quá hạn + 0% tiến độ → high; còn nhiều ngày + 90% → low; rủi ro đơn điệu theo hạn chót, tiến độ và giờ ước tính.
- `tests/test_dotnet_contract.py`: khoá contract với RiskAI .NET.
- `tests/test_api.py`: endpoint và hành vi khi chưa có mô hình.

## Docker

`Dockerfile` chạy `scripts/train.py` lúc build: không đạt cổng chất lượng thì build dừng. Container chỉ báo healthy khi `/health/ready` trả 200, tức là mô hình đã nạp.

## Dữ liệu lịch sử PostgreSQL (PMS-188)

Chạy offline trong thư mục ai-service, với biến môi trường TASK_HISTORY_DSN trỏ tới tài khoản PostgreSQL chỉ đọc đã được cấp quyền. Script mở transaction read-only và ghi CSV mới trong data/ (được bỏ qua bởi Git và Docker). CSV chỉ chứa số ngày từ ngày tạo đến hạn và nhãn. Không xuất ID, tiêu đề, mô tả, tên, email hay ngày tháng gốc.

```bash
python -m pip install "psycopg[binary]>=3.2,<4"
python scripts/export_task_history.py --output data/task_history.csv
python scripts/train_history.py --dataset data/task_history.csv
```

Nhãn lấy theo sự kiện Done gần nhất của task hiện đã hoàn thành: đúng hạn là low, trễ tối đa 24 giờ là medium, trễ hơn là high. Bỏ qua task đã xóa, thiếu hạn hoặc thiếu sự kiện Done. Hạn hiện tại có thể khác hạn khi tạo vì schema chưa lưu lịch sử thay đổi hạn. Giờ ước tính và tiến độ để trống vì không có snapshot lúc tạo. Kết quả chỉ phản ánh tập task đã hoàn thành có lịch sử Outbox, chưa đại diện cho task đang làm hoặc dữ liệu production.

| Mô hình | Nguồn đánh giá | Accuracy | Recall high |
|---|---|---:|---:|
| Baseline mô phỏng | Tập kiểm tra mô phỏng cố định | 0,9720 | 0,9790 |
| Baseline mô phỏng | Cùng tập holdout PostgreSQL | Chờ dữ liệu đủ điều kiện | Chờ dữ liệu đủ điều kiện |
| Ứng viên lịch sử | Cùng tập holdout PostgreSQL | Chờ dữ liệu đủ điều kiện | Chờ dữ liệu đủ điều kiện |

Script yêu cầu tối thiểu 20 mẫu mỗi lớp, chia holdout 25% có phân tầng, seed 42 và in báo cáo JSON cho cả hai mô hình trên cùng holdout. Khi thiếu mẫu hoặc accuracy/recall high giảm, script thoát mã 2 và không xuất ứng viên. Hai số mô phỏng ở bảng không dùng làm chuẩn so sánh trực tiếp với số đo PostgreSQL. Kiểm tra báo cáo trước khi chọn ứng viên đã xuất bằng MODEL_PATH. Build Docker mặc định huấn luyện baseline mà không cần DB hoặc CSV riêng.

## Đánh giá trên snapshot thật (PMS-222)

- Bộ lịch thi công Cambridge của Ioannis Brilakis, John Fitzsimmons và Ruodan Lu có giấy phép CC BY 4.0. Trong 188.256 bản ghi có hạn sau ngày chốt trạng thái, 181.837 thiếu ngày hoàn thành thực tế, 6.213 đã hoàn thành trước hoặc tại ngày chốt, và 206 có ngày hoàn thành sau ngày chốt. Trong 206 bản ghi này, 183 đã ghi tiến độ 100% ở ngày chốt dù mốc hoàn thành còn ở tương lai. Chỉ còn 23 bản ghi để thẩm định khi loại các trường hợp chưa xác minh được hai mốc này, dưới mức 180 cho ba lớp và ba tập. [Bộ dữ liệu Cambridge](https://doi.org/10.17863/CAM.53890)
- Project Portfolio Dataset v3 của Brett Thiele, Michael Ryan và Alireza Abbasi có giấy phép CC BY 4.0. Bảng tiến độ theo kỳ trong tám dự án và lịch phân tích EDM không cung cấp mốc hoàn thành thực tế có độ phân giải cần thiết để gán nhãn trễ tối đa 24 giờ. [Bộ dữ liệu Figshare](https://doi.org/10.6084/m9.figshare.12998822.v3)
- Bộ Jira Task Dataset v4 trên Mendeley có giấy phép CC BY 4.0. Danh mục công bố có ngày tạo và ngày xử lý, chưa xác nhận lịch sử hạn và tiến độ. Kiểm tra trực tiếp tệp bị HTTP 403. [Bộ dữ liệu Mendeley](https://data.mendeley.com/datasets/249h53865h/4)

Khi có quyền sử dụng lịch sử PMS, đặt `TASK_HISTORY_DSN` tới tài khoản PostgreSQL chỉ đọc và chỉ truyền ID các dự án được phép xuất. Đặt trước phạm vi quan sát và các mốc chia tập. Các biến dưới đây đại diện cho lựa chọn của lần đánh giá, dùng mốc ISO 8601 có múi giờ.

```bash
python -m pip install "psycopg[binary]>=3.2,<4"
python -m scripts.export_task_snapshots \
  --project-id "$PROJECT_A" --project-id "$PROJECT_B" --project-id "$PROJECT_C" \
  --from "$SNAPSHOT_START" --observed-through "$OBSERVED_THROUGH" --output data/pms_snapshots.csv
python scripts/train_snapshots.py --dataset data/pms_snapshots.csv --source pms_task_history \
  --validation-start "$VALIDATION_START" --test-start "$TEST_START" \
  --report data/pms_222_evaluation.json --output data/risk_model.joblib
```

Exporter lấy phiên bản mở đầu tiên còn hạn trong phạm vi đã chọn, giữ nguyên tiến độ và giờ ước tính tại thời điểm ghi. Giờ ước tính chưa khai báo được giữ trống. Mỗi task xuất tối đa một dòng. Hạn thay đổi hoặc task bị xóa trước khi có kết quả thì dòng đó bị loại. Lần ghi nhận Done đầu tiên trong khoảng theo dõi dùng để xác định nhãn. Task còn mở tới hết 24 giờ sau hạn thuộc lớp `high` nếu khoảng theo dõi đầy đủ. Lịch sử thiếu phiên bản cũng bị loại. CSV chỉ dùng mã task và dự án cục bộ theo bản xuất cùng các trường cần thiết cho pipeline. Script in số lượng theo lý do lọc.

Pipeline yêu cầu dự án tách biệt giữa train, validation và test, và tối thiểu 20 mẫu mỗi lớp trong từng tập. Báo cáo gồm SHA256 của CSV, số mẫu, seed, ma trận nhầm lẫn, macro-F1, precision/recall lớp `high`, average precision và khoảng bất định. Ngưỡng chọn trên validation. Mô hình ứng viên chỉ được lưu khi vượt cả cổng chất lượng và so sánh với baseline trên cùng test thật. Nhóm cần duyệt đúng gói ứng viên trước khi đưa vào CI cho luồng cảnh báo.

## Metadata và yếu tố ảnh hưởng (PMS-189, PMS-190)

GET /model-info trả model_version, trained_at_utc, data_source và metrics của model đang nạp. Khi chưa nạp được model, endpoint trả 503. GET /health/ready giữ nguyên model_loaded. Bộ pytest trong CI vẫn chạy cổng accuracy và tính đơn điệu.

POST /predict-delay giữ các trường hiện có và thêm top_factors. API RiskAI .NET chuyển tiếp thành topFactors. Mỗi phần tử có feature và impact, là chênh lệch điểm rủi ro kỳ vọng so với khi thay riêng biến đó bằng mốc tham chiếu (8 giờ, 7 ngày hoặc 50% tiến độ). Tính lại các biến dẫn xuất, bỏ qua biến thiếu và tác động bằng 0, sắp theo độ lớn tác động. Số dương đẩy dự đoán theo hướng rủi ro cao hơn và số âm theo hướng thấp hơn. Đây là giải thích cục bộ của mô hình theo mốc tham chiếu.
