# Giám sát A10

Mở dashboard **K-Flex operations** tại `http://127.0.0.1:3000/d/netflix-local`. Prometheus scrape cả hai API và dịch vụ `monitor` qua mạng Compose nội bộ. Khi kiểm tra các alert đang chờ hoặc đã firing, xem panel **Firing monitoring alerts** hoặc giao diện alert của Prometheus qua mạng nội bộ. Proxy công khai chặn endpoint metrics.

## Dữ liệu đo

- Log API và log truy cập proxy dùng JSON, cùng request ID trả về qua `X-Request-ID`. API ghi mẫu route, phương thức, mã phản hồi và thời gian xử lý. Log truy cập bỏ query string, nội dung request và header xác thực. Với báo cáo tiến độ thành công, API lấy mẫu 1% và proxy bỏ qua log truy cập. Metrics vẫn đếm toàn bộ yêu cầu và các lỗi vẫn được ghi log.
- Dashboard hiển thị request và lỗi theo route, cache hit, các job sẵn sàng và có lỗi, thời gian chờ lâu nhất, số kết nối PostgreSQL và dung lượng filesystem chứa volume PostgreSQL.
- Kết quả gửi email được lưu theo hai trạng thái thành công và thất bại. Số liệu gồm các lần gửi của worker A11 và lệnh gửi mẫu Mailpit.
- Số webhook đến và xử lý lỗi trong 24 giờ lấy từ `billing.payment_events`. Số luồng đang phát lấy từ các phiên còn hạn trong Redis.

## Cảnh báo

| Điều kiện | Ngưỡng |
|---|---|
| Lỗi API | Trên 5% phản hồi 5xx trong 5 phút, với ít nhất 20 request, kéo dài 5 phút |
| Job dồn ứ | Trên 100 job sẵn sàng hoặc job lâu nhất chờ hơn 5 phút, kéo dài 5 phút |
| Ổ đĩa | Filesystem chứa PostgreSQL dùng trên 85% trong 5 phút |
| Webhook | Có bản ghi xử lý lỗi trong 24 giờ |
| R2 | Dự báo sử dụng đạt 80% hạn mức miễn phí hoặc 80% ngân sách cấu hình trong 10 phút |

Các quy tắc được khai báo trong [alerts.yml](../infra/alerts.yml). Cảnh báo có trạng thái trong Prometheus và Grafana. Gửi thông báo ra ngoài cần cấu hình thêm một kênh nhận.

## Bật cảnh báo ngân sách R2

Đặt `R2_ANALYTICS_ACCOUNT_ID` và `R2_ANALYTICS_TOKEN` trong file môi trường của Compose. Token cần quyền đọc Analytics cho tài khoản đích. Dịch vụ `monitor` đọc Cloudflare GraphQL theo tài khoản mỗi 5 phút. Production bật kiểm tra nguồn R2 mặc định. Với môi trường không dùng R2, đặt `R2_MONITORING_ENABLED=false` và để trống hai thông tin Analytics. Đặt `R2_BUDGET_USD` mặc định là 0 để theo dõi hạn mức miễn phí. Với gói trả phí, đặt mức ngân sách USD và `R2_STANDARD_STORAGE_USD` theo đơn giá lưu trữ áp dụng cho tài khoản.

Dashboard dự báo số thao tác tháng từ dữ liệu tháng đến hiện tại và dùng đỉnh lưu trữ mỗi bucket trong 24 giờ vừa qua làm ước lượng dung lượng lưu trữ. Dự báo dành cho **R2 Standard**, áp dụng hạn mức miễn phí và làm tròn đơn vị tính phí. Hóa đơn thực tế có thể khác do cách tính lưu trữ, biến động sử dụng hoặc loại lưu trữ khác. Khi thiếu cấu hình hoặc không đọc được Analytics, dashboard không hiển thị một giá trị chi phí giả. [Cloudflare R2 Analytics](https://developers.cloudflare.com/r2/platform/metrics-analytics/) · [Giá R2](https://developers.cloudflare.com/r2/pricing/)

## Kiểm tra

Sau khi khởi động Compose và chạy seed, `node tests/integration/monitoring.mjs` kiểm tra log JSON, request ID, các chỉ số, việc chặn metrics công khai và dashboard. CI chạy thêm test dự báo chi phí và dùng promtool để xác minh các alert chuyển sang trạng thái firing với dữ liệu mẫu.
