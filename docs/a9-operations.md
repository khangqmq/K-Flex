# Vận hành A9

## Chạy local

`docker compose up --build -d` khởi động hệ thống. Chạy `./infra/seed.ps1` từ PowerShell để nạp danh mục, job mẫu và video private. Lệnh seed cũng gửi email kỹ thuật tới Mailpit tại `http://127.0.0.1:8025`. Email xác thực và đặt lại mật khẩu thuộc A11.

Catalog seed có thể chạy lại. Nếu dùng cổng storage khác, truyền `-StoragePort` tương ứng hoặc để script đọc biến `STORAGE_PORT`.

## Phát hành lên máy chủ

1. Chuẩn bị máy Linux có Docker Compose, OpenSSH, curl và `flock`. Tạo người dùng triển khai có quyền Docker và quyền ghi vào `/opt/netflix` để tạo release và cập nhật liên kết `current`. Đăng nhập GHCR trên máy chủ bằng thông tin có quyền pull các image private. Giữ cổng proxy trên loopback và trỏ reverse proxy HTTPS hoặc tunnel tới cổng đó.
2. Tạo `/opt/netflix/production.env` với quyền đọc dành cho người dùng vận hành. Cấu hình `POSTGRES_PASSWORD` và `POSTGRES_CONNECTION_STRING` khớp nhau, cùng `RUSTFS_ACCESS_KEY` và `RUSTFS_SECRET_KEY`. PostgreSQL dùng host `postgres`, database và user `netflix`. Với volume PostgreSQL đã tồn tại, biến môi trường không đổi mật khẩu đã lưu trong database. Điền cấu hình SMTP và địa chỉ site theo [Email tài khoản A11](a11-account-email.md).
3. Tạo GitHub Environment `production`. Đặt biến repository `DEPLOY_ENABLED=true` và biến environment `DEPLOY_HOST`, `DEPLOY_USER`. Tạo hai secret environment `DEPLOY_SSH_KEY` và `DEPLOY_KNOWN_HOSTS`. Lấy khóa host qua kênh tin cậy trước khi lưu `known_hosts`.
4. Khi có push lên `main`, workflow chạy kiểm tra định dạng, build, test và quét source, secret và image. Lỗi nghiêm trọng trong image API, worker hoặc proxy chặn phát hành. CI xuất báo cáo riêng cho các image hạ tầng của bên thứ ba. Job phát hành đẩy đúng các image đã kiểm tra lên GHCR với tag commit. Job deploy chạy migration rồi khởi động image mới. Con trỏ `current` chỉ đổi sau khi hai API, worker và proxy vượt qua các kiểm tra khởi động. [Workflow CI và deploy](../.github/workflows/ci.yml) · [GitHub Container Registry](https://docs.github.com/en/actions/tutorials/publish-packages/publish-docker-images)

Khi dùng reverse proxy hoặc tunnel, đặt `NGINX_REAL_IP_CONFIG` trỏ tới một file Nginx trên máy chủ. Trong file đó chỉ dùng `set_real_ip_from` cho IP thật của proxy tin cậy mà container Nginx thấy, và chọn `real_ip_header` mà proxy chủ động ghi đè. Với tunnel Cloudflare, header thường dùng là `CF-Connecting-IP`. Kiểm tra API nhận đúng IP của hai client riêng biệt trước khi mở dịch vụ công khai. Cấu hình mặc định chỉ dùng IP kết nối trực tiếp, nên tất cả truy cập qua cùng một reverse proxy sẽ chia sẻ bộ đếm IP cho đến khi bạn thiết lập real IP.

Giữ thư mục release và image của bản trước. Nếu bản mới trượt readiness, workflow thất bại và `current` vẫn trỏ tới release trước. Các container ứng viên có thể vẫn đang chạy. Khi cần quay lại, chạy `sh infra/deploy.sh /opt/netflix <image-prefix> <commit-trước>` từ thư mục release trước, sau khi kiểm tra schema hiện tại tương thích với ứng dụng đó. Nếu schema không tương thích, đánh giá backup và phương án khôi phục trước khi chuyển dữ liệu production.

## Backup PostgreSQL

Tạo bucket R2 riêng tư ở ngoài máy chủ. Tạo lifecycle rule cho prefix `postgres/`, hết hạn sau **7 ngày**. Dùng cấu hình mẫu cho bucket mới dành riêng cho backup. Áp dụng cấu hình lifecycle qua S3 thay thế các rule đang có, nên giữ lại các rule khác nếu bucket đã được sử dụng. [Mẫu lifecycle](../infra/backup-lifecycle.json) · [R2 object lifecycle](https://developers.cloudflare.com/r2/buckets/object-lifecycles/)

Trong `/opt/netflix/backup.env`, đặt `BACKUP_S3_ENDPOINT`, `BACKUP_BUCKET`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY` và tùy chọn `AWS_REGION` mặc định là `auto` cho R2. Giới hạn thông tin xác thực tới bucket backup và giữ file riêng tư. Script dùng PostgreSQL custom-format dump, kiểm tra danh mục archive trước khi tải và dọn tệp tạm sau khi hoàn tất.

Sao chép `infra/netflix-backup.service` và `infra/netflix-backup.timer` vào `/etc/systemd/system`. Unit dùng tài khoản Linux `netflix` và thư mục `/opt/netflix`. Điều chỉnh hai giá trị này nếu máy chủ dùng đường dẫn hoặc tài khoản khác. Sau `systemctl daemon-reload`, bật timer bằng `systemctl enable --now netflix-backup.timer` và chạy thử `systemctl start netflix-backup.service`. Timer chạy lúc 02:00 giờ Việt Nam hằng đêm (19:00 UTC ngày trước) và chạy bù lần bị bỏ lỡ.

## Khôi phục

Chạy `sh infra/backup.sh restore <object-key> restore_check_<tên>` với cấu hình backup và `COMPOSE_ENV_FILE=/opt/netflix/production.env`. Lệnh tạo một database mới, kiểm tra archive và khôi phục trong một transaction. Database đích đã tồn tại sẽ bị từ chối. Kiểm tra dữ liệu và chạy một bản API riêng trỏ vào database khôi phục trước khi dùng dữ liệu đó cho production.

Test tích hợp tạo dữ liệu riêng, tải backup qua API S3, tải xuống để khôi phục, đối chiếu số hàng và kiểm tra API với database đã phục hồi. Chạy test sau khi seed. Trên Windows, test dùng Git Bash và có thể nhận đường dẫn khác qua `TEST_BASH`. [Test tích hợp backup và restore](../tests/integration/backup.mjs)

| Ngày thử (UTC) | Đích lưu backup | Kết quả |
|---|---|---|
| 2026-12-19 | RustFS local trong stack Compose riêng | Đã tải dump lên, tải xuống và khôi phục sang database mới. Số dòng phim, chỉ mục tìm kiếm, hồ sơ và My List khớp. API kết nối database khôi phục, qua readiness và trả phim Sintel. |
| 2026-12-27 | RustFS local trong stack Compose riêng | Chạy lại test tải backup lên object storage, tải về và khôi phục vào database mới sau khi thêm các migration A6 và A12. API đọc được dữ liệu đã khôi phục. |
