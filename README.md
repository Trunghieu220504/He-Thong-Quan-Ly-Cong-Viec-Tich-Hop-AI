# Hệ Thống Quản Lý Công Việc Tích Hợp AI

> Hệ thống quản lý dự án kiểu Trello/Jira thu nhỏ, tích hợp AI dự đoán rủi ro trễ tiến độ.

## Tổng quan

Hệ thống cho phép quản lý dự án, task theo Kanban (kéo-thả), sprint/burndown, thông báo real-time và dashboard tổng hợp. AI đóng vai trò hỗ trợ (dự đoán trễ, gợi ý ưu tiên) — **PM là người quyết định cuối cùng, AI không tự động thay đổi dữ liệu**.

## Kiến trúc

**Clean Architecture (trong mỗi module) + Modular Monolith (toàn hệ thống)**

```
Api (Host) -> Infrastructure -> Application -> Domain (SharedKernel)
```

- Mỗi module nghiệp vụ (Identity, Projects, Tasks, Sprints, Notifications, Dashboard, RiskAI) có Domain / Application / Infrastructure / Contracts / Api riêng.
- Module chỉ giao tiếp qua `*.Contracts` (DTO + interface) và `Integration Event` (qua `IIntegrationEventBus`), cấm reference trực tiếp Domain/Infrastructure của module khác.
- Database: 1 PostgreSQL, N schema (`identity`, `projects`, `tasks`, `sprints`, `notifications`, `riskai`), không FK vật lý xuyên schema.
- Host `ProjectManagementAI.Api` là composition root duy nhất biết toàn bộ hệ thống.
- Chi tiết kiến trúc xem tài liệu `Huong_dan_trien_khai_Clean_Architecture_ModularMonolith.pdf`.

## Công nghệ

| Thành phần | Công nghệ |
|---|---|
| Backend | .NET 10, ASP.NET Core (Minimal API), EF Core + Npgsql, MediatR, FluentValidation |
| AI Service | Python 3.12, FastAPI, scikit-learn |
| Frontend | React + TypeScript (Vite), TanStack Query, Zustand, @dnd-kit, SignalR |
| Infra | PostgreSQL 16, MinIO, MailHog, Docker Compose, Nginx |
| Test & CI | xUnit, NetArchTest, Vitest, Playwright, pytest, GitHub Actions |

## Cấu trúc thư mục

```
.
├── src/
│   ├── BuildingBlocks/
│   │   ├── SharedKernel/              # Entity, AggregateRoot, ValueObject, Result, DomainEvent
│   │   ├── Application.Abstractions/  # ICommand, IQuery, ICurrentUser, IUnitOfWork
│   │   ├── Infrastructure.Persistence/# BaseDbContext, Outbox
│   │   └── EventBus/                  # IIntegrationEventBus
│   ├── Modules/
│   │   ├── Identity/                  # Đăng ký, đăng nhập, JWT, phân quyền
│   │   ├── Projects/                  # CRUD dự án, thành viên
│   │   ├── TaskManagement/            # Task/Kanban lõi
│   │   ├── Sprints/                   # Sprint, burndown
│   │   ├── Notifications/             # In-app (SignalR) + email
│   │   ├── Dashboard/                 # Tổng hợp (chỉ đọc qua Contracts)
│   │   └── RiskAI/                    # Orchestrator gọi ai-service
│   └── Host/
│       ├── ProjectManagementAI.Api/   # Composition root
│       └── ProjectManagementAI.Worker/# BackgroundService (Outbox, deadline scan)
├── tests/
│   └── ArchitectureTests/             # NetArchTest - khóa hướng phụ thuộc
├── ai-service/                        # Python FastAPI
├── web/                               # React + TypeScript
├── infra/
│   ├── docker/docker-compose.yml
│   └── scripts/
├── docs/
│   └── architecture/
├── ProjectManagementAI.slnx
└── Directory.Build.props
```

Quy tắc reference giữa các project xem mục 2.2 trong tài liệu hướng dẫn.

## Chạy từ máy sạch

Hướng dẫn này khởi động toàn bộ stack bằng Docker Compose; không cần cài .NET, Node.js hay Python trên máy host. Chỉ cần Git, Docker Desktop đang chạy và Docker Compose v2.

```powershell
git clone https://github.com/Trunghieu220504/He-Thong-Quan-Ly-Cong-Viec-Tich-Hop-AI.git
Set-Location He-Thong-Quan-Ly-Cong-Viec-Tich-Hop-AI

docker version
docker compose version
```

### 1. Tạo cấu hình local

Tạo file `.env` chỉ dùng trên máy local. File này chứa mật khẩu PostgreSQL và khóa JWT, đã được Git bỏ qua nên không được commit.

```powershell
Copy-Item infra/docker/.env.example infra/docker/.env
notepad infra/docker/.env
```

Đặt `POSTGRES_PASSWORD` và `JWT_SECRET_KEY` thành giá trị riêng, mạnh; `JWT_SECRET_KEY` cần ít nhất 32 ký tự. Giữ `VITE_API_URL=http://localhost:5000` khi chạy toàn bộ stack trên cùng máy.

### 2. Khởi động toàn bộ Compose stack

Chạy từ thư mục gốc repository. Tên project cố định `pmai-local` giúp các lệnh bên dưới chỉ tác động đến stack này.

```powershell
docker compose -p pmai-local -f infra/docker/docker-compose.yml up -d --build --wait --wait-timeout 180
docker compose -p pmai-local -f infra/docker/docker-compose.yml ps
```

Compose tạo và chờ các service sau:

| Service | Mục đích | Cổng trên máy host |
|---|---|---|
| `postgres` | PostgreSQL | `5432` |
| `api` | ASP.NET Core API | `5000` |
| `web` | React SPA qua nginx | `3000` |
| `ai-service` | FastAPI dự đoán rủi ro | `8000` |
| `mailhog` | SMTP test và giao diện email | `1025`, `8025` |

Lần build đầu tiên có thể mất vài phút vì image AI huấn luyện model trong lúc build. Các cổng trên phải đang rảnh trước khi chạy.

### 3. Kiểm tra health và truy cập dịch vụ

Sau khi `ps` báo các container đã chạy/healthy, chạy các lệnh sau. `/health` là liveness của tiến trình API; `/health/ready` kiểm tra API đã kết nối được PostgreSQL.

```powershell
Invoke-WebRequest http://localhost:3000/ | Select-Object StatusCode
Invoke-WebRequest http://localhost:5000/health | Select-Object StatusCode
Invoke-WebRequest http://localhost:5000/health/ready | Select-Object StatusCode
Invoke-WebRequest http://localhost:8000/health/ready | Select-Object StatusCode
Invoke-WebRequest http://localhost:8025/ | Select-Object StatusCode
docker compose -p pmai-local -f infra/docker/docker-compose.yml exec postgres pg_isready -U pmai -d pmai
```

Mỗi HTTP request phải trả `200`; PostgreSQL phải in `accepting connections`. Sau đó truy cập:

- Web: `http://localhost:3000`
- API readiness: `http://localhost:5000/health/ready`
- AI readiness: `http://localhost:8000/health/ready`
- MailHog: `http://localhost:8025`

### 4. Chạy smoke E2E

`tests/smoke/smoke-test.ps1` chạy luồng end-to-end qua các service đang chạy: đăng ký/đăng nhập, project, task, phân quyền, sprint, dashboard, thông báo và RiskAI. Mỗi lượt tạo dữ liệu mới trong PostgreSQL local.

```powershell
pwsh -File tests/smoke/smoke-test.ps1 -Mode Week5 -AiState Available
```

Lệnh phải kết thúc bằng `PASS Week5 smoke (AI Available)`. Để kiểm tra nhánh AI không khả dụng, chỉ dừng `ai-service`, chạy smoke lại rồi khởi động lại service:

```powershell
docker compose -p pmai-local -f infra/docker/docker-compose.yml stop ai-service
pwsh -File tests/smoke/smoke-test.ps1 -Mode Week5 -AiState Unavailable
docker compose -p pmai-local -f infra/docker/docker-compose.yml start ai-service
```

`-Mode Baseline` là hợp đồng API ngắn hơn; dùng khi cần xác nhận nhanh các endpoint Identity, Projects, Tasks, Sprints và RiskAI. `-Mode Week5` là lựa chọn nghiệm thu đầy đủ và yêu cầu các endpoint notifications, Task v2 và dashboard đã có trong nhánh.

### 5. Chạy browser E2E

Giữ Compose stack ở bước 2 đang chạy, rồi cài browser Chromium của Playwright và chạy E2E từ thư mục `web`. Phần này yêu cầu thay đổi Playwright của PMS-199 đã được nhập. Test dùng `http://localhost:3000` cho web và `http://localhost:5000` cho API; có thể đổi hai URL bằng `E2E_BASE_URL` và `E2E_API_BASE_URL`.

```powershell
Set-Location web
npm ci
npx playwright install chromium
npm run test:e2e
Set-Location ..
```

Khi lỗi, báo cáo HTML và trace/screenshot nằm dưới `web/test-results/e2e/`.

### 6. Xem log và dừng stack

```powershell
docker compose -p pmai-local -f infra/docker/docker-compose.yml logs --tail 200
docker compose -p pmai-local -f infra/docker/docker-compose.yml down
```

Lệnh `down` giữ lại volume PostgreSQL. Chỉ dùng lệnh dưới đây khi muốn xóa toàn bộ dữ liệu local, bao gồm dữ liệu do smoke tạo:

```powershell
docker compose -p pmai-local -f infra/docker/docker-compose.yml down --volumes
```

Chi tiết riêng của Docker stack nằm tại [infra/docker/WEEK5.md](infra/docker/WEEK5.md).

## Chạy backend local (không Docker)

```bash
# Một lần duy nhất trên mỗi máy: khóa ký JWT (>= 32 ký tự, KHÔNG commit)
dotnet user-secrets init --project src/Host/ProjectManagementAI.Api
dotnet user-secrets set "Jwt:SecretKey" "<chuoi-ngau-nhien-it-nhat-32-ky-tu>" --project src/Host/ProjectManagementAI.Api

docker compose -f infra/docker/docker-compose.yml up -d postgres
dotnet restore
dotnet build
dotnet run --project src/Host/ProjectManagementAI.Api
```

Thiếu `Jwt:SecretKey` thì host báo lỗi ngay khi khởi động. Trên CI/Docker dùng biến môi trường `Jwt__SecretKey`.

### Chạy test

```bash
dotnet test tests/ArchitectureTests -c Release
dotnet test --filter "Category!=Integration"
```

## Quy ước làm việc

| Quy ước | Mô tả |
|---|---|
| Nhánh | `main` (deploy), `develop` (tích hợp), `feature/<ISSUE>-<module>-<tên>`, `fix/*`, `hotfix/*` |
| Commit | `feat(taskmanagement): ...`, `fix(identity): ...`, `chore(infra): ...` |
| PR | Bắt buộc qua PR vào `develop`/`main`, tối thiểu 1 approve, CI phải xanh |
| CODEOWNERS | Mỗi module có owner riêng, tự động yêu cầu review |
| CI | `backend-test`, `frontend-test`, `ai-test`, `architecture-test`, `docker-build` là required checks |

Chi tiết GitHub workflow xem `.github/workflows/`.

## Thành viên

| # | Thành viên | Vai trò |
|---|---|---|
| 1 | Khuất Trung Hiếu | Nhóm trưởng & Kiến trúc |
| 2 | Hoàng Phi Hải | Backend nghiệp vụ |
| 3 | Nguyễn Đức Phương | Backend & AI |
| 4 | Nguyễn Trọng Bảo Anh | Frontend |
| 5 | Đào Xuân Hòa | Testing, CI/CD & Deploy |
