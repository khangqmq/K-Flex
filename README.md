# Nền tảng xem phim

Project dùng Angular 22, ASP.NET Core .NET 10 và PostgreSQL 17. Hai bản API chạy cùng ứng dụng modular monolith sau Nginx. Worker nền chạy riêng và dùng hàng đợi PostgreSQL. [Yêu cầu dự án](docs/2026-11-30-movie-platform-requirements-vi.md) · [Thiết kế dữ liệu](docs/database-design.md)

## Chạy local

Bật Docker Desktop rồi chạy ở thư mục gốc.

```powershell
docker compose up --build -d
```

Compose tự áp dụng migration theo thứ tự và lưu phiên bản trong `public.schema_migrations`. Khi PostgreSQL và Redis sẵn sàng, mở trang tại [localhost:8080](http://127.0.0.1:8080). Nếu cổng bận, đặt `WEB_PORT` trước khi chạy Compose.

| Điểm truy cập | Địa chỉ mặc định |
|---|---|
| Angular | http://127.0.0.1:8080 |
| API live / ready | http://127.0.0.1:8080/health/live và /health/ready |
| API system | http://127.0.0.1:8080/api/system |
| Mailpit | http://127.0.0.1:8025 |
| Grafana | http://127.0.0.1:3000 |
| RustFS S3 API / console | http://127.0.0.1:9000 và http://127.0.0.1:9001 |

Compose dùng thông tin đăng nhập mẫu và các cổng chỉ mở trên loopback. PostgreSQL, Redis, Prometheus và các cổng API nội bộ nằm trong mạng Compose. [Cấu hình Compose](compose.yaml) · [RustFS local](https://docs.rustfs.com/en/installation/container/docker)

## Kiến trúc trong repo

- `apps/backend/src/Api` chứa host ASP.NET Core, DTO, health endpoints và metrics nội bộ. `Worker` là host xử lý job mẫu, có FFmpeg trong image.
- `apps/backend/src/Modules` chứa các project Identity, Billing, Catalog, Search, Media, Playback và Activity. Chúng được build vào ứng dụng, triển khai cùng host API. `Platform` chứa phần dùng chung như model hàng đợi và kết nối PostgreSQL.
- `apps/backend/migrations` tạo các schema và bảng của phần nền tảng. Mỗi file SQL có transaction khi chạy độc lập. [Thứ tự migration](docs/database-design.md#thứ-tự-migration)
- `apps/web` chứa Angular. `apps/media-edge` mô tả cách phân phối HLS từ R2 private qua cổng kiểm quyền. [Media edge](apps/media-edge/README.md)
- `infra` chứa Dockerfile, proxy và cấu hình Prometheus/Grafana.

## Seed và kiểm tra

```powershell
./infra/seed.ps1
./tests/architecture/module-boundaries.ps1
./tests/integration/smoke.ps1
```

Seed thêm một tựa phim mẫu, một job và một MP4 tổng hợp trong bucket private của RustFS. Script smoke kiểm tra Angular, readiness, metrics nội bộ, ràng buộc schema, một job thật trong Postgres và API còn lại khi dừng một bản. [Smoke test](tests/integration/smoke.ps1) · [CI](.github/workflows/ci.yml)

## Phạm vi hiện tại

Repo có khung chạy local, DTO/model Identity và migration cho bảy module. Worker hiện xử lý job mẫu `system.noop`. Các luồng đăng ký và gửi mail, catalog/TMDB, checkout sandbox, upload và phát HLS, backup ngoài máy chủ và deploy public thuộc các giai đoạn tính năng trong tài liệu yêu cầu.
