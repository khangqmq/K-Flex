# Upload, phát phim và Premium

## Chạy thử local

Khởi động Docker Compose và mở site qua `http://127.0.0.1:8080`. Đăng nhập bằng tài khoản admin, mở chi tiết phim rồi chọn upload một video nguồn mà bạn có quyền phân phối. File đi thẳng tới object storage qua URL ký trước. Nginx chuyển tiếp URL tới RustFS ở local. Worker tải nguồn về, chuyển sang HLS có các mức chất lượng phù hợp với video nguồn, mã hoá các đoạn bằng AES-128 và công bố bản mới khi đã tạo xong toàn bộ output. File đang upload chưa được xác nhận sẽ được dọn sau 24 giờ.

Sau khi có video sẵn sàng, dùng hồ sơ đã chọn của một tài khoản đã xác thực email và có Premium. Trình phát chọn mức chất lượng theo mạng. API cấp quyền phát có thời hạn và giới hạn hai thiết bị đang hoạt động. Trình phát báo tiến độ mỗi 10 giây. Redis giữ quyền phát ngắn hạn và PostgreSQL lưu tiến độ theo hồ sơ. Nginx đọc playlist, key và segment từ bucket riêng sau khi API kiểm tra quyền. Endpoint phát, key và segment đều dùng `no-store`.

## Cấu hình Stripe sandbox

Trong cùng tài khoản Stripe test, cấu hình `STRIPE_TEST_SECRET_KEY`, `STRIPE_PREMIUM_PRICE_ID` và `STRIPE_WEBHOOK_SECRET`. Mức giá là một Stripe Price định kỳ. Checkout mở trên Stripe và gói chỉ kích hoạt sau khi server xử lý thanh toán thành công. Đăng ký endpoint `POST /api/billing/webhook` cho các sự kiện `invoice.paid`, `invoice.payment_failed`, `customer.subscription.updated` và `customer.subscription.deleted`, rồi dùng signing secret của endpoint đó. Với local có thể dùng Stripe CLI chuyển tiếp sự kiện tới origin local và dùng signing secret mà lệnh listen trả về. [Stripe Checkout](https://docs.stripe.com/payments/checkout/build-subscriptions) · [Stripe webhooks](https://docs.stripe.com/webhooks)

Khi thử bằng thẻ test trên trang **Gói đăng ký** tại `/account/subscription`, đợi server ghi nhận webhook rồi kiểm tra quyền phát. Thử hủy trong trang quản lý gói. Quyền xem kéo dài tới thời điểm đã thanh toán, sau đó endpoint cấp quyền và gia hạn phiên đều từ chối. Banner của site ghi số thẻ dùng riêng cho sandbox.

Webhook hợp lệ được lưu vào `billing.payment_events` theo mã sự kiện Stripe trước khi API trả `204`. Nếu PostgreSQL chưa lưu được, API trả `503` để Stripe gửi lại. Tác vụ chạy nền trên mỗi bản API đọc trạng thái hiện tại từ Stripe, ghi thay đổi gói và audit log trong cùng giao dịch. Nếu xử lý lỗi sau khi API đã phản hồi, sự kiện được giữ lại để tự thử lại sau 10 giây. [Kiểm thử B9](../tests/integration/billing.mjs)

## Cấu hình R2 và Cloudflare

Trong `production.env`, đặt `PUBLIC_SITE_ORIGIN` thành origin HTTPS của site. Cấu hình `R2_MEDIA_ENDPOINT` với endpoint S3 của tài khoản R2, `R2_MEDIA_BUCKET` với bucket private, và `R2_MEDIA_ACCESS_KEY` cùng `R2_MEDIA_SECRET_KEY` với quyền object chỉ dành cho bucket media. CORS của bucket cho phép origin của site thực hiện `PUT` kèm `Content-Type`. Browser upload thẳng tới R2 trong môi trường production. [R2 presigned URLs và CORS](https://developers.cloudflare.com/r2/api/s3/presigned-urls/)

Giữ các route playback và billing ở chế độ bypass cache tại Cloudflare. Kiểm tra cache của danh mục công khai riêng theo README. Dùng bucket backup ngoài máy chủ với lifecycle 7 ngày và chạy một lần restore thử để lưu lại ngày và kết quả trên máy chủ dự kiến. SMTP và DNS, R2 Analytics và cảnh báo, cùng quy trình deploy đã có tài liệu riêng. [Vận hành A9](a9-operations.md) · [Giám sát A10](a10-monitoring.md) · [Email A11](a11-account-email.md)
