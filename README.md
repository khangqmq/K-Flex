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

Seed thêm 26 phim ngắn, một mục phim bộ, một job, một MP4 tổng hợp trong bucket private của RustFS và gửi một email kiểm tra vào Mailpit. Script smoke kiểm tra Angular, readiness, metrics nội bộ, ràng buộc schema, một job thật trong Postgres và API còn lại khi dừng một bản. [Smoke test](tests/integration/smoke.ps1) · [CI](.github/workflows/ci.yml)

Hướng dẫn cấu hình pipeline, backup mỗi đêm và khôi phục được ghi trong [Vận hành A9](docs/a9-operations.md).
Dashboard, metrics và cảnh báo được mô tả trong [Giám sát A10](docs/a10-monitoring.md).
Luồng xác thực, đặt lại mật khẩu và cấu hình gửi mail được mô tả trong [Email tài khoản A11](docs/a11-account-email.md).
Upload video, phát HLS và Stripe sandbox được mô tả trong [Upload, phát phim và Premium](docs/part-a-media-and-billing.md).

## Danh mục phim

Trang chủ và trang chi tiết đọc dữ liệu qua API Catalog từ PostgreSQL. Chọn **Movies** hoặc **Series** trên thanh điều hướng rồi có thể lọc thêm theo thể loại, quốc gia sản xuất và năm phát hành. Danh mục và tìm kiếm mặc định hiển thị tối đa 12 phim mỗi trang. Lưới có 4 cột trên desktop và 2 cột trên mobile. Chạy lệnh sau để nhập riêng danh mục, hoặc chạy `./infra/seed.ps1` để nạp cả video mẫu.

```powershell
Get-Content -Raw infra/catalog.sql | docker compose exec -T postgres psql -X -U netflix -d netflix -v ON_ERROR_STOP=1
./tests/integration/catalog.ps1
```

Dữ liệu mẫu có thể nạp lại. File SQL cập nhật 16 phim ngắn Blender, 10 phim câm Mỹ, mục danh mục Caminandes và thứ tự hai bộ sưu tập. Mỗi trang chi tiết có nguồn và ghi công. Phim có trailer được xác minh sẽ hiện liên kết đến nguồn trailer. [Dữ liệu danh mục](infra/catalog.sql) · [Blender Open Movies](https://studio.blender.org/films/) · [Nguồn ảnh Caminandes](https://studio.blender.org/projects/caminandes-2/) · [Quyền sử dụng nội dung Blender](https://studio.blender.org/remixing/) · [Library of Congress](https://www.loc.gov/collections/national-screening-room/about-this-collection/)

Ảnh phim câm lưu dưới dạng WebP. Nguồn ảnh lưu trữ theo tựa phim nằm trong bảng dưới.

| Phim | Nguồn ảnh |
|---|---|
| The Great Train Robbery | [Poster gốc](https://commons.wikimedia.org/wiki/File:The_Great_Train_Robbery,_Edwin_S._Porter,_Edison_Films,_1903_Poster.jpg) |
| The Kiss | [Ảnh lưu trữ](https://www.loc.gov/pictures/resource/cph.3c27560/) |
| The Enchanted Drawing | [Khung hình](https://commons.wikimedia.org/wiki/File:The_Enchanted_Drawing.ogv) |
| Humorous Phases of Funny Faces | [Khung hình](https://commons.wikimedia.org/wiki/File:Humorous_Phases_of_Funny_Faces_HD.webm) |
| Gertie the Dinosaur | [Bản vẽ sản xuất](https://www.loc.gov/pictures/item/2002706759/) |
| The Dinosaur and the Missing Link | [Khung hình](https://commons.wikimedia.org/wiki/File:The_Dinosaur_and_the_Missing_Link_A_Prehistoric_Tragedy_(1917).webm) |
| Dream of a Rarebit Fiend | [Khung hình](https://commons.wikimedia.org/wiki/File:Edwin_S._Porter_(1906)_Dream_of_a_Rarebit_Fiend.ogv) |
| Fun in a Bakery Shop | [Khung hình](https://commons.wikimedia.org/wiki/File:Fun_in_a_bakery_shop.jpg) |
| Little Nemo | [Khung hình](https://commons.wikimedia.org/wiki/File:Little_Nemo_1911_film_still_Nemo_and_Princess_in_dragon%27s_mouth.jpg) |
| How a Mosquito Operates | [Khung hình](https://commons.wikimedia.org/wiki/File:Winsor_McCay_(1912)_How_a_Mosquito_Operates_still.jpg) |

Admin có thể mở **Edit film** trên trang chi tiết để đổi tên và mô tả. Khi lưu, API đổi phiên bản cache Redis cho cả danh mục. Lần đọc kế tiếp tại origin thấy dữ liệu mới khi Redis hoạt động. Cache công khai dùng Redis riêng với TTL ngẫu nhiên 45–60 giây, còn phim không tồn tại có TTL 8–12 giây. Bộ nhớ cache danh mục có thể giải phóng khóa theo LRU mà không ảnh hưởng bộ đếm đăng nhập. Mục tiêu cập nhật tới người dùng là tối đa **80 giây** với cấu hình bên dưới, tính cả trường hợp Redis không nhận được lệnh đổi phiên bản hoặc dữ liệu đổi từ job nền. [Test sửa phim và cache](tests/integration/catalog-edit.mjs)

Khi một mục cache bị trượt, hai bản API dùng chung khóa Redis theo khóa cache và phiên bản danh mục. Chỉ bản đang giữ khóa đọc PostgreSQL. Các request cùng khóa trong mỗi bản API chờ chung một lần tải. Khóa hết hạn sau 10 giây nếu tiến trình dừng, và request đã ngắt kết nối không hủy lần tải mà request khác đang chờ. Nếu Redis mất kết nối, mỗi bản API vẫn gộp các lần tải đang chạy cùng khóa trong tiến trình của mình. Chỉ số `netflix_catalog_cache_loads_total` đếm số lần cache phải đọc database. CI gửi đồng thời 1.000 request tới hai bản API, kiểm tra truy vấn đang chờ trong PostgreSQL và đối chiếu số lần tải. [Test B1](tests/integration/cache-stampede.mjs) · [Khóa Redis](https://redis.io/docs/latest/develop/clients/patterns/distributed-locks/)

**Cloudflare.** Tạo Cache Rule chỉ cho GET tới `/`, `/movies`, các trang dưới `/movies/` và API dưới `/api/catalog/`. Đặt **Eligible for cache** và chọn Edge TTL dùng Cache-Control của origin, bypass nếu thiếu header. Giữ query string đầy đủ trong cache key, giữ TTL trình duyệt theo origin và tắt phục vụ dữ liệu cũ trong lúc tái xác thực cho rule này. Dùng rule **Bypass cache** cho `/profiles`, `/api/profiles/`, `/api/auth/` và `/api/admin/`, gồm cả đường dẫn gốc của mỗi nhóm. Origin gửi `no-store` cho các trang và API riêng. Sau khi cấu hình trên tên miền, gọi lặp lại một GET công khai để kiểm tra `CF-Cache-Status: HIT` rồi kiểm tra các URL riêng có `no-store` và không có HIT. [Cloudflare Cache Rules](https://developers.cloudflare.com/cache/how-to/cache-rules/settings/)

## Đồng bộ TMDB

Lấy **API Read Access Token** trong tài khoản TMDB, đặt `TMDB_READ_TOKEN` trong file `.env` local, rồi chạy `docker compose up -d --build worker`. Worker tự nhận job PostgreSQL khi đến hạn và cập nhật tối đa 20 phim của trang Popular đầu tiên, mỗi **12 giờ** sau một lần thành công. Trang chủ hiển thị hàng **Popular on TMDB**. Job cập nhật danh sách và chi tiết phim trong cùng transaction và giữ tên, mô tả mà admin đã chỉnh.

Worker chờ ít nhất 250 ms giữa các lần gọi và đặt timeout 5 giây mỗi lần. Lỗi HTTP tạm thời được thử lại tối đa hai lần, với backoff 1 rồi 2 giây cộng jitter. HTTP 429 tôn trọng `Retry-After`. Các lần đồng bộ thất bại hẹn chạy lại sau 15 rồi 30 giây cộng jitter. Sau ba lần đồng bộ thất bại liên tiếp, circuit breaker ngừng gọi TMDB ít nhất 15 phút hoặc lâu hơn nếu TMDB yêu cầu. Sau đó một worker được thử đồng bộ, với mỗi HTTP request chỉ thử một lần. Nếu thử thành công, lịch về 12 giờ. Trạng thái breaker lưu cùng job trong PostgreSQL và tồn tại qua các lần restart worker.

Trang chủ, chi tiết phim và tìm kiếm tiếp tục đọc dữ liệu tốt gần nhất từ PostgreSQL hoặc cache trong thời gian TMDB lỗi. Bài thử B2 mô phỏng lỗi HTTP 503 và gửi 300 request qua 30 luồng đồng thời để đối chiếu dữ liệu. Khi thiếu token, danh mục local vẫn dùng dữ liệu mẫu. [Test tích hợp với TMDB giả lập](tests/integration/tmdb.mjs) · [Circuit Breaker](https://learn.microsoft.com/azure/architecture/patterns/circuit-breaker)

Logo TMDB của Travis Bell được dùng nguyên bản theo CC BY-SA 4.0. [Nguồn logo](https://commons.wikimedia.org/wiki/File:Tmdb.new.logo.svg) · [Giấy phép](https://creativecommons.org/licenses/by-sa/4.0/)

## Phạm vi hiện tại

Repo có khung chạy local, tài khoản và hồ sơ, danh mục và tìm kiếm, upload và phát HLS, cùng luồng checkout sandbox. Worker xử lý video, email tài khoản, job mẫu `system.noop` và đồng bộ TMDB khi có token. Triển khai công khai cần các cấu hình máy chủ, R2, Stripe và SMTP nêu trong tài liệu vận hành.

## Đăng ký và đăng nhập

Trên thanh điều hướng, chọn **Log in**, rồi chọn **Create account** để tạo tài khoản viewer và hồ sơ đầu tiên. Đăng nhập bằng email và mật khẩu vừa đặt. Chọn **Remember me** để giữ phiên tối đa 30 ngày sau khi đóng trình duyệt. Nếu bỏ chọn, cookie chỉ sống theo phiên trình duyệt và phiên hết hạn ở máy chủ sau tối đa 24 giờ. Chọn **Log out** để thu hồi phiên hiện tại.

Tạo một admin mới từ PowerShell. Lệnh hỏi mật khẩu và chuyển qua stdin.

```powershell
$secret = Read-Host 'Admin password (12-128 characters)' -AsSecureString
([pscredential]::new('admin', $secret)).GetNetworkCredential().Password |
    docker compose exec -T api dotnet Netflix.Api.dll create-admin admin@example.com
```

Access token có hạn 10 phút. Mỗi luồng đăng ký hoặc đăng nhập cho phép tối đa 5 lần thử theo email và 30 lần theo IP trong một phút. Khi triển khai qua CDN, cấu hình Nginx lấy IP thật từ proxy tin cậy và phục vụ HTTPS để cookie `Secure` hoạt động. [Test tích hợp A1](tests/integration/auth.ps1)

## Hồ sơ và My List

Sau khi đăng nhập, chọn hồ sơ ở trang **Profiles**. Tại đây có thể thêm, đổi tên và xóa hồ sơ. Mỗi tài khoản giữ từ một đến ba hồ sơ. Khi xóa hồ sơ, máy chủ cũng xóa danh sách phim đã lưu và tiến độ xem của hồ sơ đó.

Mở trang chi tiết một phim và chọn **Add to My List** để lưu vào hồ sơ đang dùng. Quay lại **Profiles** để xem hoặc xóa phim đã lưu và xem hàng **Continue Watching**. Hãy chọn lại hồ sơ sau khi tải lại trang. Hàng **Continue Watching** hiển thị tiến độ đã ghi trong cơ sở dữ liệu. Luồng trình phát gửi tiến độ thuộc A7. [Test tích hợp A2](tests/integration/profiles.mjs)

## API, tài khoản và quyền riêng tư

API trả lỗi dưới dạng Problem Details (`application/problem+json`). `/health/live` kiểm tra API còn chạy và `/health/ready` kiểm tra PostgreSQL cùng Redis xác thực. Proxy công khai trả 404 cho `/metrics`. Prometheus đọc metrics qua mạng Compose nội bộ.

Mở **Account** trong menu hồ sơ để tự xóa tài khoản. Người dùng xác nhận bằng mật khẩu hiện tại. Hồ sơ, My List, tiến độ xem và phiên của tài khoản được xóa cùng nhau. Trang **Privacy** có liên kết ở chân trang.

Khi tài khoản có Premium đang hoạt động, API xác nhận hủy gói Stripe trước khi xóa dữ liệu. Đặt `STRIPE_TEST_SECRET_KEY` trong `.env` để bật hủy gói sandbox. Nếu nhà cung cấp lỗi hoặc chưa cấu hình, tài khoản và dữ liệu vẫn được giữ để người dùng thử lại. API kiểm tra trạng thái gói trước mỗi lần xóa, kể cả khi Stripe đã hủy gói ở lần thử trước. [Test tích hợp A8](tests/integration/account-deletion.mjs) · [Stripe Cancel a subscription](https://docs.stripe.com/api/subscriptions/cancel)

## Tìm kiếm

Nhập từ khóa vào ô **Search films**. Ngay từ ký tự đầu tiên, ô tìm kiếm hiển thị tối đa 8 tên phim có chứa phần đã nhập. Bấm vào gợi ý hoặc dùng phím mũi tên và Enter để mở phim.

API `GET /api/search?q=sintel` tìm theo tên và mô tả bằng PostgreSQL full-text search và `pg_trgm`. Kết quả hỗ trợ phân trang cursor, ưu tiên tên khớp chính xác và cập nhật cùng transaction khi dữ liệu phim thay đổi. [Test tích hợp](tests/integration/search.ps1)
