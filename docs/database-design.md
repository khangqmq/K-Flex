# Thiết kế PostgreSQL

Thiết kế cho ASP.NET Core API và worker nền dùng chung PostgreSQL. Phạm vi gồm dữ liệu của 7 module, hàng đợi, các giao dịch quan trọng và chỉ mục cho Phần A và Phần B bắt buộc. [Tài liệu yêu cầu](./2026-11-30-movie-platform-requirements-vi.md) · [Thuật ngữ](../GLOSSARY.md)

## Quy ước chung

- Mỗi module sở hữu một schema. `platform` sở hữu hàng đợi; `playback` giữ phiên ngắn hạn trong Redis và chỉ dùng một sequence Postgres để cấp thứ tự phiên. Các module gọi hàm công khai và truyền cùng connection/transaction khi cần commit nguyên tử.
- Mọi ID công khai dùng UUID ngẫu nhiên do backend sinh. ID bên ngoài giữ kiểu gốc và chỉ dùng nội bộ. Thời điểm dùng `timestamptz` và truyền UTC. Cột mặc định `NOT NULL`; dấu `?` cho phép NULL. `UQ` là unique, `FK` là khóa ngoại.
- Cho phép FK liên schema với `ON DELETE RESTRICT` để cơ sở dữ liệu chặn bản ghi mồ côi. SQL, join, ghi và xoá dữ liệu đi qua module sở hữu bảng. Cascade chỉ dùng nội bộ schema. Áp dụng quy tắc này trong bài kiểm tra kiến trúc B7. [PostgreSQL constraints](https://www.postgresql.org/docs/current/ddl-constraints.html)
- Trạng thái dùng `text` với `CHECK` theo tập giá trị của bảng. Module cập nhật trạng thái với điều kiện trên trạng thái hiện tại trong transaction. Cấp role migration riêng và dùng truy vấn tham số hóa trong API và worker.

## Quan hệ chính

```mermaid
erDiagram
    accounts ||--|{ profiles : owns
    accounts ||--o{ refresh_families : opens
    refresh_families ||--o{ refresh_tokens : rotates
    accounts ||--o{ email_tokens : requests
    accounts ||--o| subscriptions : has
    profiles ||--o{ progress : records
    profiles ||--o{ my_list : saves
    movies ||--o{ progress : receives
    movies ||--o{ my_list : appears_in
    movies ||--o{ movie_genres : tagged
    genres ||--o{ movie_genres : groups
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

Webhook xác minh chữ ký trước khi ghi event và enqueue job trong cùng transaction. Trả `2xx` sau commit, hoặc khi event trùng đã được nhận bền vững. Worker xử lý billing tuần tự ở bản đầu, lấy trạng thái hiện hành của subscription và invoice liên quan từ nhà cung cấp, rồi cập nhật trạng thái và đánh dấu event đã xử lý trong cùng transaction, có kiểm tra lease. Chỉ một sự kiện thanh toán đã xác minh kèm thông tin kỳ đã trả mới cấp thêm thời gian Premium. Sự kiện của subscription cũ không ghi đè subscription hiện tại. Khi chưa xác định được trạng thái bên nhà cung cấp, retry job và giữ quyền đã lưu. Event ID dùng để chống trùng và tạo khóa audit. Timestamps nhận webhook chỉ dùng theo dõi. [Stripe webhook delivery và event ordering](https://docs.stripe.com/webhooks)

Khi xóa tài khoản, một transaction đánh dấu đang xóa, thu hồi phiên và enqueue job huỷ gói. Mọi đường cấp phiên hoặc checkout kiểm tra cờ này. Job dùng mã tham chiếu để huỷ gói có thể retry. Sau khi huỷ được xác nhận, gọi lần lượt các module dọn activity, phiên, hồ sơ, subscription và tài khoản trong một transaction. Webhook đến muộn cho tài khoản đang xóa hoặc đã xóa không cấp lại quyền. Xóa dữ liệu riêng khỏi Redis và lưu backup theo cửa sổ 7 ngày của A9.

## Catalog và Search

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `catalog.movies` | `id uuid`, `tmdb_id bigint?`, `title text`, `overview text`, `release_year smallint?`, `rating numeric(3,1)?`, `poster_path text?`, `backdrop_path text?`, `trailer_url text?`, `attribution text`, `active_asset_id uuid?`, `created_at timestamptz`, `updated_at timestamptz`, `deleted_at timestamptz?` | PK `id`, UQ `tmdb_id` khi có giá trị, điểm 0–10, index riêng phần `(created_at DESC, id DESC) WHERE deleted_at IS NULL`. FK `(id, active_asset_id) → media.assets(movie_id, id)`. |
| `catalog.genres` | `id uuid`, `tmdb_id bigint?`, `slug text`, `name text` | PK `id`, UQ `slug`, UQ `tmdb_id` khi có giá trị. |
| `catalog.movie_genres` | `movie_id uuid`, `genre_id uuid` | PK `(movie_id, genre_id)`, hai FK về catalog, index `(genre_id, movie_id)` cho trang thể loại. |
| `catalog.lists` | `id uuid`, `slug text`, `title text`, `display_order integer`, `refreshed_at timestamptz?` | PK `id`, UQ `slug`, index `(display_order, id)`. |
| `catalog.list_items` | `list_id uuid`, `movie_id uuid`, `rank integer` | PK `(list_id, movie_id)`, hai FK về catalog, UQ `(list_id, rank)`, rank dương. |
| `search.documents` | `movie_id uuid`, `title text`, `overview text`, `fts tsvector` | PK/FK `movie_id → catalog.movies`, GIN `fts`, GIN `title gin_trgm_ops`. |

`catalog` gọi `search` để upsert hoặc xóa document trong transaction chỉnh phim. Xóa phim khỏi danh mục bằng `deleted_at`, đồng thời gỡ asset đang phát và document. Activity giữ tham chiếu cho đến khi được dọn và ẩn phim đã xóa thông qua hàm đọc của catalog. Import TMDB nhận đủ dữ liệu trước khi thay danh sách trong một transaction. Import giữ nguyên cờ xoá và asset phát. Chỉ invalidate cache sau commit để giữ dữ liệu tốt gần nhất.

Search lọc ứng viên bằng full-text trên tên và mô tả hoặc trigram trên tên, cho điểm cao hơn khi khớp tên. Bắt đầu với cấu hình FTS `simple` cho tên đa ngôn ngữ. Xếp hạng ổn định theo `(score DESC, movie_id DESC)` trong mỗi truy vấn. [PostgreSQL pg_trgm](https://www.postgresql.org/docs/current/pgtrgm.html)

## Media và Playback

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `media.assets` | `id uuid`, `movie_id uuid`, `source_key text`, `expected_bytes bigint`, `state text`, `master_playlist_key text?`, `duration_ms bigint?`, `error_code text?`, `upload_expires_at timestamptz`, `created_at timestamptz`, `updated_at timestamptz` | PK `id`, FK `movie_id → catalog.movies`, UQ `source_key` và `(movie_id, id)`. Kích thước và thời lượng phải dương. Asset `ready` phải có playlist và thời lượng. Index `(movie_id, created_at DESC, id DESC)` và `(upload_expires_at, id) WHERE state = 'pending_upload'`. |
| `media.encryption_keys` (B10) | `asset_id uuid`, `key_ciphertext bytea`, `key_version smallint`, `created_at timestamptz` | PK/FK `asset_id → media.assets`. Ciphertext chứa nonce và thông tin xác thực, khóa mã hóa dùng để bọc key nằm ngoài PostgreSQL. |

Chuyển trạng thái `pending_upload → uploaded → processing → ready`, `pending_upload → abandoned` khi quá 24 giờ và `processing → failed` khi hết lượt thử. Xác nhận upload sau khi kiểm tra object, đồng thời chuyển sang `uploaded` và enqueue job encode. Worker ghi output R2 theo `asset_id/lease_token`, rồi kiểm tra lease hiện hành trong transaction cập nhật `ready`, trỏ `active_asset_id` đến output đã hoàn chỉnh và đánh dấu job xong. Nếu đang encode lại một phim, bản đang phát vẫn tồn tại đến khi bản mới được công bố. Dọn prefix dở dang bằng job có thể chạy lại. Khi có upload đồng thời, chỉ xuất bản asset nếu phim vẫn hiện hành và asset mới hơn phiên bản đang phục vụ, so theo `(created_at, id)` dưới khóa của catalog.

Playback giữ phiên theo account, thiết bị, profile và asset trong Redis. Thao tác cấp/gia hạn nguyên tử loại phiên hết hạn và chặn thiết bị thứ ba. Mỗi lần bắt đầu xem cấp `playback_epoch` từ một sequence PostgreSQL. Giá trị nội bộ này tăng qua các lần Redis khởi động lại, còn heartbeat chỉ dùng Redis. Quyền cấp và gia hạn dựa trên entitlement hiện tại của `billing`.

## Activity

| Bảng | Cột | Ràng buộc và chỉ mục |
|---|---|---|
| `progress` | `profile_id uuid`, `movie_id uuid`, `position_ms bigint`, `playback_epoch bigint`, `report_seq bigint`, `reported_at timestamptz`, `completed_at timestamptz?` | PK `(profile_id, movie_id)`, FK về profile và phim, vị trí và số thứ tự không âm, index `(profile_id, reported_at DESC, movie_id DESC) WHERE completed_at IS NULL`. |
| `my_list` | `profile_id uuid`, `movie_id uuid`, `added_at timestamptz` | PK `(profile_id, movie_id)`, FK về profile và phim, index `(profile_id, added_at DESC, movie_id DESC)`. |

Mỗi bản tin mang sequence do client tăng trong phiên đã được server cấp. Redis chỉ giữ bản lớn hơn theo `(playback_epoch, report_seq)` cho mỗi profile/phim, nên lần tua lùi vẫn được giữ nếu mới hơn. Phiên bắt đầu gần nhất được ưu tiên khi cùng hồ sơ mở cùng phim trên hai thiết bị. Khi xem tiếp, đọc cả Redis và Postgres, chọn theo cùng quy tắc. Worker flush theo lô mỗi 5 giây lúc đầu, upsert có điều kiện so phiên bản và chỉ bỏ cờ dirty sau commit nếu phiên bản trong Redis vẫn trùng snapshot đã ghi. Khi bản ghi chưa flush gần 30 giây, ngừng xác nhận thêm bản ghi tạm cho đến khi đệm hồi phục. Trong sự cố Redis, chỉ xác nhận ghi tiến độ nếu đã ghi bền vững trong giới hạn tải của Postgres. Kiểm chứng cửa sổ mất dữ liệu bằng test crash và đo tải B6.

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
5. `media.encryption_keys` khi thực hiện B10. Đối soát B20 dùng cùng mô hình subscription.
