# Thiết kế PostgreSQL

Thiết kế cho ASP.NET Core API và worker nền dùng chung PostgreSQL. Phạm vi gồm dữ liệu của 7 module, hàng đợi, các giao dịch quan trọng và chỉ mục cho Phần A và Phần B bắt buộc. [Tài liệu yêu cầu](./2026-11-30-movie-platform-requirements-vi.md) · [Thuật ngữ](../GLOSSARY.md)

## Quy ước chung

- Mỗi module sở hữu một schema. `platform` sở hữu hàng đợi; `playback` giữ phiên ngắn hạn trong Redis và chỉ dùng một sequence Postgres để cấp thứ tự phiên. Các module gọi hàm công khai và truyền cùng connection/transaction khi cần commit nguyên tử.
- Mọi ID công khai dùng UUID ngẫu nhiên do backend sinh. ID bên ngoài giữ kiểu gốc và chỉ dùng nội bộ. Thời điểm dùng `timestamptz` và truyền UTC. Cột mặc định `NOT NULL`; dấu `?` cho phép NULL. `UQ` là unique, `FK` là khóa ngoại.
- Cho phép FK liên schema với `ON DELETE RESTRICT` để cơ sở dữ liệu chặn bản ghi mồ côi. SQL, join, ghi và xoá dữ liệu đi qua module sở hữu bảng. Cascade chỉ dùng nội bộ schema. Áp dụng quy tắc này trong bài kiểm tra kiến trúc B7. [PostgreSQL constraints](https://www.postgresql.org/docs/current/ddl-constraints.html)
- Hàm SQL công khai được khai báo trong migration dưới tên `schema.api_...`. Thân hàm thực hiện truy vấn trên bảng thuộc schema sở hữu và có thể gọi API công khai của schema khác. API và worker điều phối nghiệp vụ qua các hàm công khai, kể cả khi các thao tác dùng chung transaction. CI kiểm tra tham chiếu .NET, SQL xác định được khi biên dịch và thân hàm hoặc view trong migration, rồi báo đường dẫn và dòng có vi phạm. [Kiểm tra ranh giới module](../tests/architecture/module-boundaries.ps1)
- Trạng thái dùng `text` với `CHECK` theo tập giá trị của bảng. Module cập nhật trạng thái với điều kiện trên trạng thái hiện tại trong transaction. Cấp role migration riêng và dùng truy vấn tham số hóa trong API và worker.

## Quan hệ chính

```mermaid
erDiagram
    accounts ||--|{ profiles : owns
    accounts ||--o{ refresh_families : opens
    refresh_families ||--o{ refresh_tokens : rotates
    refresh_families ||--o{ access_tokens : issues
    accounts ||--o{ email_tokens : requests
    accounts ||--o| subscriptions : has
    profiles ||--o{ progress : records
    profiles ||--o{ my_list : saves
    movies ||--o{ progress : receives
    movies ||--o{ my_list : appears_in
    movies ||--o{ movie_genres : tagged
    genres ||--o{ movie_genres : groups
    movies ||--o{ movie_countries : produced_in
    countries ||--o{ movie_countries : groups
    movies ||--o{ list_items : appears_in
    lists ||--o{ list_items : contains
    movies ||--o| documents : indexed_as
    movies ||--o{ assets : has
```

Một phim có thể có nhiều asset. `movies.active_asset_id` chọn tối đa một asset đã sẵn sàng thuộc chính phim đó. `audit_log`, `payment_events` và `jobs` có vòng đời lưu giữ riêng, chi tiết ở các bảng dưới.

## Identity

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `accounts` | `id uuid`, `email text`, `normalized_email text`, `password_hash text`, `role text`, `email_verified_at timestamptz?`, `deletion_requested_at timestamptz?`, `created_at timestamptz` | PK `id`, UQ `normalized_email` sau chuẩn hóa nhất quán trong backend, role `viewer/admin`. |
| `profiles` | `id uuid`, `account_id uuid`, `name text`, `created_at timestamptz` | PK `id`, FK `account_id → accounts`, tên sau trim dài 1–60 ký tự, index `(account_id, created_at DESC, id DESC)`. |
| `refresh_families` | `id uuid`, `account_id uuid`, `created_at timestamptz`, `expires_at timestamptz`, `revoked_at timestamptz?` | PK `id`, FK `account_id → accounts`, index `(account_id)`. Một họ token cho mỗi lần đăng nhập. |
| `refresh_tokens` | `id uuid`, `family_id uuid`, `token_hash bytea`, `issued_at timestamptz`, `used_at timestamptz?` | PK `id`, UQ `token_hash`, FK `family_id → refresh_families`, unique index riêng phần `(family_id) WHERE used_at IS NULL` giữ tối đa một token hiện hành. |
| `access_tokens` | `token_hash bytea`, `family_id uuid`, `expires_at timestamptz` | PK `token_hash`, FK `family_id → refresh_families`, index `family_id` và `expires_at`. Token thường hết hạn sau 10 phút, hoặc ngay khi phiên bị thu hồi. |
| `email_tokens` | `id uuid`, `account_id uuid`, `purpose text`, `token_hash bytea`, `key_version smallint`, `issued_at timestamptz`, `expires_at timestamptz`, `used_at timestamptz?` | PK `id`, UQ `token_hash`, FK `account_id → accounts`, index `(account_id, purpose)` và `(expires_at)`, purpose `verify_email/reset_password`, hạn sau thời điểm cấp. |
| `audit_log` | `id uuid`, `account_id uuid?`, `event_type text`, `event_key text?`, `details jsonb`, `created_at timestamptz` | PK `id`, UQ `event_key` khi có giá trị, index `(account_id, created_at DESC, id DESC)`. ID tài khoản ở đây dùng để tra cứu nội bộ. Chỉ lưu chi tiết theo danh sách trường cho phép và gỡ liên kết tài khoản khi xoá. |

**Đăng ký và hồ sơ.** Tạo account, hồ sơ đầu tiên và job email trong cùng transaction. Thêm hoặc xóa hồ sơ khóa dòng account trước khi đếm, để cả hai thao tác cùng giữ giới hạn 1–3. Khi xóa hồ sơ, khóa dòng profile trước khi gọi `activity` xóa My List và progress, rồi xóa profile trong cùng transaction. Luồng ghi activity khóa tham chiếu đến profile thông qua `identity` trước khi ghi, kể cả flush theo lô. Dữ liệu Redis cho profile đã xóa hết hiệu lực và batch bỏ qua ID không còn tồn tại.

**Refresh và email.** Refresh khóa account rồi khóa họ token, đánh dấu token cũ đã dùng và phát token mới trong một transaction. Phát hiện dùng lại thì commit thu hồi cả họ và ghi audit trước khi trả lỗi. Giữ hash của token đã dùng đến khi họ token hết hạn. Reset mật khẩu đổi hash, tiêu thụ token và thu hồi mọi họ token trong cùng transaction. API kiểm tra account và họ token còn hiệu lực trước thao tác cần xác thực. Job email giữ account ID, mục đích và UUID dự kiến của token. Ở lần gửi đầu, worker sinh token từ UUID và khóa HMAC ngoài database, lưu hash, rồi gửi email với khóa chống trùng của nhà cung cấp. Retry trong hạn dùng lại đúng nội dung và khóa gửi. Dùng hạn 24 giờ cho xác thực và 30 phút cho reset, tính từ lần cấp token. Job hết hạn yêu cầu người dùng gửi lại. Chọn nhà cung cấp có cơ chế chống trùng phù hợp với cửa sổ retry.

## Billing

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `subscriptions` | `account_id uuid`, `provider text`, `provider_customer_id text?`, `provider_subscription_id text?`, `status text`, `paid_through_at timestamptz?`, `updated_at timestamptz` | PK/FK `account_id → identity.accounts`, UQ `(provider, provider_subscription_id)` khi có giá trị. Trạng thái `pending/active/past_due/cancel_at_period_end/expired`. `active` và `cancel_at_period_end` bắt buộc có `paid_through_at`. |
| `payment_events` | `id uuid`, `provider text`, `provider_event_id text`, `event_type text`, `provider_object_id text`, `received_at timestamptz`, `processed_at timestamptz?`, `outcome text?` | PK `id`, UQ `(provider, provider_event_id)`, index `(provider, provider_object_id, received_at DESC, id DESC)`. Chỉ giữ mã tham chiếu và kết quả xử lý. |

Tài khoản mặc định Free. Premium áp dụng khi trạng thái là `active`, `cancel_at_period_end` hoặc `past_due` và thời gian hiện tại vẫn trước `paid_through_at`. Một lần thanh toán thất bại không kéo dài kỳ đã trả. Khi hết kỳ, quyền tự hết theo timestamp. Quay về từ checkout chỉ hiển thị trạng thái hiện có.

Webhook xác minh chữ ký trước khi ghi sự kiện. API kiểm tra trạng thái hiện hành của subscription dưới khóa tài khoản, ghi kết quả xử lý cùng phần cập nhật gói rồi trả `2xx` sau commit. Chỉ sự kiện thanh toán đã xác minh kèm thông tin kỳ đã trả mới cấp thêm thời gian Premium. Sự kiện của subscription cũ không ghi đè subscription hiện tại. Khi nhà cung cấp chưa phản hồi được, API ghi lỗi, giữ quyền đã lưu và trả `503` để Stripe gửi lại. Event ID dùng để chống trùng. [Stripe webhook delivery và event ordering](https://docs.stripe.com/webhooks)

Luồng A8 khóa dòng tài khoản và subscription khi xác nhận xóa bằng mật khẩu. Với gói đang chạy, API kiểm tra trạng thái rồi yêu cầu Stripe sandbox hủy ngay. Sau khi nhà cung cấp xác nhận, các module dọn activity, phiên, hồ sơ, subscription và tài khoản trong cùng transaction PostgreSQL. Khi nhà cung cấp lỗi, transaction hoàn tác và người dùng có thể thử lại. Checkout, webhook và xóa tài khoản dùng cùng thứ tự khóa tài khoản và subscription. Cửa sổ giữ backup thuộc A9.

## Catalog và Search

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `catalog.movies` | `id uuid`, `tmdb_id bigint?`, `title text`, `overview text`, `release_year smallint?`, `rating numeric(3,1)?`, `poster_path text?`, `backdrop_path text?`, `trailer_url text?`, `attribution text`, `source_url text?`, `editorial_override boolean`, `active_asset_id uuid?`, `created_at timestamptz`, `updated_at timestamptz`, `deleted_at timestamptz?` | PK `id`, UQ `tmdb_id` khi có giá trị, điểm 0–10, index riêng phần `(created_at DESC, id DESC) WHERE deleted_at IS NULL`. FK `(id, active_asset_id) → media.assets(movie_id, id)`. |
| `catalog.genres` | `id uuid`, `tmdb_id bigint?`, `slug text`, `name text` | PK `id`, UQ `slug`, UQ `tmdb_id` khi có giá trị. |
| `catalog.movie_genres` | `movie_id uuid`, `genre_id uuid` | PK `(movie_id, genre_id)`, hai FK về catalog, index `(genre_id, movie_id)` cho trang thể loại. |
| `catalog.countries` | `code text`, `name text` | PK `code` gồm hai ký tự viết hoa theo ISO 3166-1 alpha-2. |
| `catalog.movie_countries` | `movie_id uuid`, `country_code text` | PK `(movie_id, country_code)`, hai FK về catalog, index `(country_code, movie_id)`. |
| `catalog.lists` | `id uuid`, `slug text`, `title text`, `display_order integer`, `refreshed_at timestamptz?` | PK `id`, UQ `slug`, index `(display_order, id)`. |
| `catalog.list_items` | `list_id uuid`, `movie_id uuid`, `rank integer` | PK `(list_id, movie_id)`, hai FK về catalog, UQ `(list_id, rank)`, rank dương. |
| `search.documents` | `movie_id uuid`, `title text`, `overview text`, `release_year smallint?`, `poster_path text?`, `fts tsvector` | PK/FK `movie_id → catalog.movies`, GIN cho `fts` và trigram cho `title`, `overview`. |

Trigger `search.sync_movie_document` đồng bộ document trong cùng transaction với thao tác trên `catalog.movies`, kể cả khi nhập dữ liệu bằng SQL. Module Search chỉ truy vấn schema của mình. Xóa phim khỏi danh mục bằng `deleted_at`, đồng thời gỡ asset đang phát và document. Activity giữ tham chiếu cho đến khi được dọn và ẩn phim đã xóa thông qua hàm đọc của catalog. Import TMDB nhận đủ dữ liệu trước khi thay danh sách trong một transaction. Import giữ nguyên cờ xoá và asset phát. Chỉ invalidate cache sau commit để giữ dữ liệu tốt gần nhất.

Search lọc ứng viên bằng full-text và trigram trên tên và mô tả, cho điểm cao hơn khi khớp tên. Dùng cấu hình FTS `simple` cho tên đa ngôn ngữ. Xếp hạng theo `(score DESC, movie_id DESC)` và gắn cursor với truy vấn. [PostgreSQL pg_trgm](https://www.postgresql.org/docs/17/pgtrgm.html)

`catalog.movies.content_type` có giá trị `movie` hoặc `series`, mặc định `movie` cho dữ liệu trước migration. Mỗi phim hoặc loạt phim có thể gắn với nhiều quốc gia sản xuất. Bộ lọc duyệt danh mục kết hợp loại, thể loại, quốc gia và năm phát hành, với thứ tự keyset theo ID phim.

## Media và Playback

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `media.assets` | `id uuid`, `movie_id uuid`, `source_key text`, `expected_bytes bigint`, `state text`, `master_playlist_key text?`, `duration_ms bigint?`, `error_code text?`, `upload_expires_at timestamptz`, `created_at timestamptz`, `updated_at timestamptz` | PK `id`, FK `movie_id → catalog.movies`, UQ `source_key` và `(movie_id, id)`. Kích thước và thời lượng phải dương. Asset `ready` phải có playlist và thời lượng. Index `(movie_id, created_at DESC, id DESC)` và `(upload_expires_at, id) WHERE state = 'pending_upload'`. |
| `media.encryption_keys` (B10) | `asset_id uuid`, `key_ciphertext bytea`, `key_version smallint`, `created_at timestamptz` | PK/FK `asset_id → media.assets`. Ciphertext chứa nonce và thông tin xác thực, khóa mã hóa dùng để bọc key nằm ngoài PostgreSQL. |

Chuyển trạng thái `pending_upload → uploaded → processing → ready`, `pending_upload → abandoned` khi quá 24 giờ và `processing → failed` khi hết lượt thử. Xác nhận upload sau khi kiểm tra object, đồng thời chuyển sang `uploaded` và enqueue đúng một job encode trong một câu SQL nguyên tử. Worker giữ lease 30 giây, gia hạn mỗi 10 giây và dừng lượt encode nếu mất lease. Nếu tiến trình chết, worker khác nhận lại job sau khi lease hết hạn. Lỗi tạm thời được thử tối đa ba lượt, với thời gian chờ 20 giây rồi 40 giây cộng jitter.

Mỗi lượt encode ghi output theo `asset_id/lease_token`. Chỉ lease còn hiệu lực được cập nhật `ready`, trỏ `active_asset_id` đến output đã hoàn chỉnh và đánh dấu job xong trong cùng transaction. Worker dọn prefix dở dang qua các bản ghi `media.encode_attempts` sau một phút ân hạn và quét lại sau năm phút để dọn object đến muộn. Khi container worker khởi động lại, worker dọn thư mục tạm còn sót từ lượt trước. Nếu đang encode lại một phim, bản đang phát vẫn tồn tại đến khi bản mới được công bố. Khi có upload đồng thời, chỉ xuất bản asset nếu phim vẫn hiện hành và asset mới hơn phiên bản đang phục vụ, so theo `(created_at, id)` dưới khóa của catalog. [Kiểm thử tranh job, SIGKILL và dọn HLS B3](../tests/integration/media.mjs)

Playback giữ phiên theo account, thiết bị, profile và asset trong `redis-progress`. Thao tác cấp/gia hạn nguyên tử loại phiên hết hạn và chặn thiết bị thứ ba. Mỗi lần bắt đầu xem cấp `playback_epoch` từ một sequence PostgreSQL. API gộp các lần kiểm tra quyền xem vào cùng truy vấn PostgreSQL, với khoảng chờ gom lô 2 ms khi ít yêu cầu. Mỗi báo cáo hợp lệ gia hạn phiên và cập nhật bộ đệm bằng một thao tác Redis nguyên tử.

## Activity

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `progress` | `profile_id uuid`, `movie_id uuid`, `position_ms bigint`, `playback_epoch bigint`, `report_seq bigint`, `reported_at timestamptz`, `completed_at timestamptz?` | PK `(profile_id, movie_id)`, FK về profile và phim, vị trí và số thứ tự không âm, index `(profile_id, reported_at DESC, movie_id DESC) WHERE completed_at IS NULL`. |
| `my_list` | `profile_id uuid`, `movie_id uuid`, `added_at timestamptz` | PK `(profile_id, movie_id)`, FK về profile và phim, index `(profile_id, added_at DESC, movie_id DESC)`. |

API trả `204` sau khi Redis nhận báo cáo. Bộ đệm giữ một bản cho mỗi cặp hồ sơ và phim. Cả Redis và PostgreSQL ưu tiên `(playback_epoch, report_seq)` lớn hơn, vì vậy một lần tua lùi mới hơn vẫn được giữ. Xem tiếp và trang Continue Watching đối chiếu bộ đệm với dữ liệu đã lưu, bao gồm trạng thái hoàn tất.

Worker ghi tối đa 1.024 mục mỗi lô bằng một câu lệnh PostgreSQL. Worker xóa đúng phiên bản đã ghi sau khi commit và giữ các cập nhật đến trong lúc ghi. `redis-progress` dùng AOF đồng bộ đĩa mỗi giây, volume `progress-data` và chính sách `noeviction`. Khi Redis đầy hoặc gián đoạn, API trả `503` cho báo cáo chưa được nhận. Khi worker hoặc PostgreSQL gián đoạn, các mục đã nhận vẫn nằm trong Redis để ghi lại sau. [Redis persistence](https://redis.io/docs/latest/operate/oss_and_stack/management/persistence/)

CI kiểm tra xem tiếp trước khi flush, báo cáo sai thứ tự và phục hồi sau khi Redis bị dừng đột ngột. Bài đo tải gửi 5.000 báo cáo/giây qua proxy với hai API replica trong một project Compose riêng. Đặt `COMPOSE_PROJECT_NAME` theo mẫu `netflix-b6-check`, chọn `WEB_PORT` và mạng ingress riêng, khởi động `proxy` và `worker`, rồi chạy `node tests/integration/progress-load.mjs`. Script biên dịch bộ tạo tải Go trong Docker và kiểm tra p95 từ thời điểm gửi theo lịch, số phản hồi thành công, số lô PostgreSQL thực ghi và vị trí cuối cùng của từng hồ sơ thử nghiệm. [Kiểm thử tích hợp](../tests/integration/playback.mjs) · [Bài đo tải](../tests/integration/progress-load.mjs)

## Hàng đợi

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `platform.jobs` | `id uuid`, `kind text`, `payload jsonb`, `dedup_key text`, `state text`, `available_at timestamptz`, `attempts integer`, `max_attempts integer`, `lease_token uuid?`, `lease_until timestamptz?`, `last_error_code text?`, `created_at timestamptz`, `finished_at timestamptz?` | PK `id`, UQ `(kind, dedup_key)`, trạng thái `queued/running/succeeded/dead`, `0 ≤ attempts ≤ max_attempts`, max dương, lease bắt buộc khi `running`. Index `(available_at, id) WHERE state = 'queued'` và `(lease_until, id) WHERE state = 'running'`. |

Worker claim job đến hạn bằng `FOR UPDATE SKIP LOCKED`, chuyển sang `running`, tăng attempt và cấp lease token mới trong một transaction ngắn. Gia hạn lease và xác nhận hoàn thành đều đối chiếu đúng lease còn hiệu lực. Lease hết hạn đưa job về hàng đợi nếu còn lượt thử, hoặc chuyển `dead` và thực hiện dọn dẹp theo loại job. Job retry có backoff và jitter. Dọn dòng job đã hoàn tất sau thời hạn lưu giữ, còn ràng buộc chống lặp nghiệp vụ vẫn nằm ở bảng của module sở hữu. [PostgreSQL SELECT locking clause](https://www.postgresql.org/docs/current/sql-select.html#SQL-FOR-UPDATE-SHARE)

## Phân trang và nghiệm thu

- Cursor chứa khóa sắp xếp và ID phụ, gắn với bộ lọc hiện hành. My List dùng `(added_at, movie_id)`, Continue Watching dùng `(reported_at, movie_id)`, phim theo thể loại dùng `movie_id` trong index `(genre_id, movie_id)`, hàng trang chủ dùng `rank` theo từng list. Search dùng `(score, movie_id)` với cùng truy vấn và bộ lọc. Điểm động vẫn cần xếp hạng tập ứng viên, nên đo riêng với truy vấn phổ biến và truy vấn rộng.
- Kiểm chứng rằng 10 yêu cầu tạo hồ sơ đồng thời chỉ thành công 1 lần khi tài khoản đã có 2 hồ sơ. Thử xóa hồ sơ trong lúc worker flush và kiểm tra không còn activity.
- Kiểm chứng token xác thực/reset chỉ dùng một lần, refresh reuse thu hồi đúng họ token, và reset thu hồi tất cả họ token của tài khoản.
- Kiểm chứng webhook trùng hoặc đảo thứ tự, hết kỳ thanh toán, đồng bộ search ngay sau commit và worker hết lease khi đang tạo HLS.
- Chạy `EXPLAIN (ANALYZE, BUFFERS)` cho keyset ở trang sâu với seed đủ lớn. Chạy k6 cho mốc B6 5.000 báo cáo/giây và đối chiếu số batch ghi Postgres. Các ngưỡng trong thiết kế là tiêu chí nghiệm thu.

## Thứ tự migration

1. `identity` và `platform.jobs` để làm luồng đăng ký, hồ sơ đầu tiên và email.
2. `catalog` và `search` cùng extension `pg_trgm`.
3. `media`, rồi thêm FK `catalog.movies.active_asset_id` sau khi cả hai bảng đã tồn tại.
4. `billing`, `activity` và sequence của `playback`.
5. Hoàn thiện bản chiếu Search, tự đồng bộ từ Catalog và nạp lại dữ liệu phim hiện có.
6. Thêm loại nội dung và quốc gia sản xuất vào Catalog.
7. Thêm `catalog.movies.source_url` để lưu nguồn riêng của từng phim, cùng cột ghi công hiện có.
8. Thêm `identity.access_tokens` cho phiên A1.
9. Thêm `catalog.movies.editorial_override` để job TMDB giữ tên và mô tả admin đã chỉnh.
10. `media.encryption_keys` khi thực hiện B10. Đối soát B20 dùng cùng mô hình subscription.
