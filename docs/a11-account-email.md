# Xác thực email và đặt lại mật khẩu A11

Khi chạy Compose local, mở Mailpit tại `http://127.0.0.1:8025` để lấy email. Đăng ký sẽ đưa email xác thực vào hàng đợi PostgreSQL. Người dùng có thể đăng nhập, duyệt phim và xem trailer ngay. Mở **Account** để xem trạng thái email hoặc chọn **Resend verification email**. Mỗi tài khoản chưa xác thực có thể gửi lại tối đa một lần mỗi phút. Trang đăng nhập có **Forgot password?** và luôn trả cùng thông báo khi nhận yêu cầu hợp lệ, kể cả khi địa chỉ chưa đăng ký hoặc lượt gửi đã đạt giới hạn.

Worker sinh token ngẫu nhiên 32 byte khi xử lý job. Database lưu bản băm và mã tài khoản. Link xác thực có hạn 24 giờ, link đặt lại mật khẩu có hạn 30 phút, tính từ lúc worker phát hành. Link nằm trong phần fragment của URL. Trang chỉ gửi token lên API khi người dùng xác nhận. Đổi mật khẩu thu hồi mọi phiên và ghi sự kiện `password_reset` trong cùng transaction. Worker gộp các yêu cầu đang chờ cùng loại và thử lại khi SMTP lỗi, bắt đầu khoảng 15 giây và tối đa một giờ giữa hai lần thử, tối đa 24 lần. Grafana ghi nhận kết quả từng lần gửi. Job hoàn tất được giữ 30 ngày.

API kiểm tra trạng thái xác thực trực tiếp từ database. `GET /api/billing/upgrade-eligibility` trả 403 cho người dùng chưa xác thực và 204 sau khi xác thực. Endpoint tạo phiên checkout A12 dùng cùng policy `verified-email`.

## Gửi email qua tên miền triển khai

Compose production yêu cầu cấu hình máy chủ SMTP, địa chỉ gửi và địa chỉ gốc của website. Thiết lập các biến sau trong `production.env` của máy chủ. Ví dụ cấu hình dùng Resend SMTP với STARTTLS. Giữ credential SMTP trong cấu hình riêng của máy chủ. [Resend SMTP](https://resend.com/docs/send-with-smtp) · [STARTTLS trong .NET](https://learn.microsoft.com/en-us/dotnet/api/system.net.mail.smtpclient.enablessl)

```dotenv
PUBLIC_SITE_ORIGIN=https://your-site.example
SMTP_HOST=smtp.resend.com
SMTP_PORT=587
SMTP_FROM=no-reply@mail.your-site.example
SMTP_USERNAME=resend
SMTP_PASSWORD=
```

1. Thêm tên miền gửi vào tài khoản nhà cung cấp. Thêm bản ghi SPF và DKIM do nhà cung cấp cấp vào DNS rồi xác minh tên miền trên dashboard. Với Resend, giữ đúng tên bản ghi tại subdomain return-path do dịch vụ cấp. [Xác thực tên miền Resend](https://resend.com/docs/dashboard/domains/introduction) · [Return path](https://resend.com/changelog/custom-return-path)
2. Thiết lập bản ghi TXT DMARC trên tên miền gửi hoặc áp dụng chính sách tương ứng từ tên miền cha. Đối chiếu `Authentication-Results` trong một email nhận thực tế để xác nhận SPF, DKIM và DMARC đều pass. Tắt click tracking cho email xác thực và đặt lại mật khẩu để link đi trực tiếp tới website. [Kiểm tra khả năng gửi mail](https://resend.com/guides/email/deliverability/why-emails-go-to-spam)

Với Compose local dùng cổng tùy chỉnh, mặc định link lấy cổng từ `WEB_PORT`. Có thể ghi đè bằng `PUBLIC_SITE_ORIGIN`. Chạy `node tests/integration/email-auth.mjs` trên Compose local dành cho kiểm thử. Test chủ động dừng và bật lại Mailpit để mô phỏng lỗi SMTP.
