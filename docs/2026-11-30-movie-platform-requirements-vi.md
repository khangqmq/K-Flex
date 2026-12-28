# Nền tảng xem phim trực tuyến: cần xây dựng gì

Ngày: 2026-11-30 · Dành cho: nhóm phát triển · Bản tiếng Việt, mở rộng từ `2026-11-30-movie-platform-requirements.md`

Tài liệu này mô tả hệ thống phải làm gì và được nghiệm thu thế nào. Cách xây là việc của các bạn: cột của bảng, route API, khoá cache, thuật toán, thư viện. Một số quyết định đã được chốt sẵn, và các bạn phải tự tìm hiểu để giải thích được vì sao chốt như vậy (§2).

## 0. Cách đọc tài liệu

Yêu cầu chia làm hai phần. Phần A (cơ bản) là kiến thức backend phổ biến, đọc tài liệu và thử vài lần là làm được. Phần B (nâng cao) đòi hỏi hiểu về xử lý đồng thời, lỗi từng phần, hiệu năng hoặc bảo mật.

Mỗi mục ghi thêm "bắt buộc" hoặc "điểm cộng". Mục bắt buộc phải có thì dự án mới tính là xong. Mục điểm cộng chỉ làm sau khi phần bắt buộc đã chạy và có bằng chứng; bỏ qua cũng không sao.

Thứ tự làm đề xuất:

1. Đọc §2 và viết ghi chú quyết định cho từng mục.
2. Tự thiết kế bảng, API và luồng dữ liệu, rồi review thiết kế trước khi code.
3. Làm Phần A cho tới khi chạy được từ đầu đến cuối.
4. Làm Phần B, mục bắt buộc trước, điểm cộng sau.

Bảng ở §14 liệt kê mọi mục để chấm điểm. Danh sách việc ở §15 chia các mục thành từng việc theo thứ tự làm, để theo dõi tiến độ.

## 1. Dự án trong một trang

Chúng ta xây một website xem phim kiểu Netflix để làm portfolio. Dự án tập trung vào phần hệ thống:

- vẫn nhanh khi nhiều người dùng cùng lúc,
- không mất hoặc hỏng dữ liệu quan trọng,
- vẫn chạy khi một dịch vụ nó phụ thuộc bị hỏng,
- khó bị tấn công hoặc lạm dụng,
- và mỗi điều trên đều có bằng chứng: một bài test, một kết quả load test hoặc một dashboard.

Sản phẩm cuối cùng gồm:

1. Một website công khai (tên miền thật, HTTPS) mà ai cũng thử được.
2. Một README, trong đó mỗi khẳng định có link tới bằng chứng.
3. Một thư mục ghi chú quyết định giải thích từng lựa chọn lớn.

### Người dùng trải nghiệm gì

1. Mở trang, thấy các hàng phim (Trending, Popular, theo thể loại) với poster và trailer.
2. Đăng ký bằng email và mật khẩu, bấm link xác thực trong email, rồi chọn hoặc tạo hồ sơ ("Who's watching?"). Một tài khoản có tối đa 3 hồ sơ.
3. Tìm phim, gõ sai chính tả vẫn ra.
4. Thêm phim vào My List.
5. Tài khoản Free chỉ xem được trailer. Để xem phim đầy đủ, người dùng nâng cấp lên Premium và thanh toán bằng thẻ test của sandbox; không có tiền thật nào được trừ.
6. Bấm phát một phim mã nguồn mở; phim chạy mượt và tự đổi chất lượng theo tốc độ mạng.
7. Đóng tab, lúc khác quay lại thì phim chạy tiếp từ chỗ đã dừng.
8. Quên mật khẩu thì đặt lại qua email.

Admin có thể tải phim mới lên, và hệ thống chuyển đổi phim sang định dạng phát trực tuyến ở chế độ chạy nền.

Mọi chữ hiển thị trên website đều viết bằng tiếng Anh: giao diện, tên các hàng phim, nút bấm, thông báo lỗi trả về từ API, trang admin và trang quyền riêng tư. Tài liệu này viết tiếng Việt, nhưng những chữ trong ngoặc kép như "My List" hay "Log out" là chữ hiển thị thật trên site.

## 2. Các quyết định đã chốt và bài tập tìm hiểu

Các quyết định dưới đây không đổi. Với mỗi quyết định, mỗi bạn viết một ghi chú dài tối đa một trang, trả lời bốn câu:

- Chúng ta chọn gì?
- Có những lựa chọn nào khác? (ít nhất hai)
- Vì sao lựa chọn này hợp với dự án này: nhóm nhỏ, một máy chủ, ngân sách thấp?
- Khi nào lựa chọn này sẽ sai, và dấu hiệu nào cho thấy phải đổi?

Ghi chú để trong repo (ví dụ `docs/decisions/`) và có link từ README.

### 2.1 Bảng quyết định

| # | Quyết định | Lý do ngắn |
|---|---|---|
| D1 | Một ứng dụng chính chia module rõ ràng (modular monolith), cộng một worker chạy nền riêng. Không dùng microservices. | Microservices tốn khoảng một nửa công sức vào hạ tầng. Chọn thiết kế đơn giản hơn rồi bảo vệ nó bằng số liệu cho thấy tư duy senior hơn. |
| D2 | Postgres là cơ sở dữ liệu chính và là nguồn sự thật duy nhất. | Tin cậy, và bớt một thứ phải vận hành. |
| D3 | Tìm kiếm dùng chính Postgres, không dùng Elasticsearch, OpenSearch hay Meilisearch. | Vài nghìn phim không cần một cụm tìm kiếm riêng, và bớt được một thứ phải đồng bộ. |
| D4 | Redis chỉ giữ dữ liệu tạm cần truy cập nhanh. | Mất Redis không được làm mất dữ liệu quan trọng (§5). |
| D5 | Hàng đợi job nằm trong Postgres, không dùng RabbitMQ, Kafka hay SQS. | Tạo job và ghi dữ liệu nằm chung một transaction, và bớt một thứ phải vận hành. |
| D6 | Video và file upload nằm trong Cloudflare R2 (object storage tương thích S3). API không bao giờ tự truyền byte video. | Video rất nặng. R2 không tính phí tải xuống, và điều khoản của Cloudflare chỉ cho phục vụ video qua CDN gói miễn phí khi video nằm trên dịch vụ của Cloudflare như R2. |
| D7 | Phát video bằng HLS mã hoá AES-128, gọi là "DRM-lite". Không dùng DRM thật (Widevine, FairPlay). | DRM thật cần giấy phép và tốn tiền. DRM-lite đủ để thể hiện cách nghĩ về bảo vệ nội dung. |
| D8 | Không microservices, không Kubernetes, không chạy nhiều region. Chạy bằng Docker Compose. | Quá tốn kém cho một máy chủ. |
| D9 | Chỉ dùng nội dung hợp pháp: các phim mở của Blender (Big Buck Bunny, Sintel, Tears of Steel, Elephants Dream, Spring, Cosmos Laundromat) có ghi công, và thông tin phim cùng trailer từ TMDB có ghi công. | Đưa phim có bản quyền lên là dự án phải dừng. |
| D10 | Chỉ admin được upload video. | Cho người dùng upload sẽ kéo theo kiểm duyệt và lạm dụng. |
| D11 | Production chạy trên một máy chủ nhỏ (khoảng 4 CPU, 8 GB RAM) sau Cloudflare gói miễn phí. Ngoài tiền máy chủ và tên miền, chi phí là $0. | Ngân sách. Thiết kế không được để xảy ra hoá đơn bất ngờ. |
| D12 | Ngôn ngữ và framework do các bạn chọn. | Dự án chấm kiến trúc, không chấm stack. |
| D13 | Thanh toán chỉ chạy ở chế độ sandbox/test, không bao giờ nhận tiền thật. Người dùng nhập thẻ trên trang thanh toán của nhà cung cấp (hosted checkout), dữ liệu thẻ không bao giờ đi qua server của chúng ta. Đề xuất Stripe ở chế độ test; nếu không mở được tài khoản Stripe thì dùng PayPal Sandbox hoặc VNPay Sandbox. Code gọi nhà cung cấp qua một interface để đổi được nhà cung cấp. | Site chỉ dùng để demo, nên sandbox đủ để thể hiện toàn bộ luồng thanh toán. Không chạm vào dữ liệu thẻ thì không phải lo chuẩn bảo mật thẻ (PCI DSS). |
| D14 | Email (xác thực tài khoản, đặt lại mật khẩu) gửi qua một dịch vụ gửi email có gói miễn phí, và luôn gửi từ hàng đợi job, không gửi ngay trong request. | Tự vận hành máy chủ mail thì email dễ vào thư rác. Gửi ngay trong request thì dịch vụ email chậm hoặc chết sẽ làm hỏng việc đăng ký. |

### 2.2 Nội dung cần tìm hiểu

Với mỗi quyết định, dưới đây là những nội dung cần nắm và những câu hỏi ghi chú phải trả lời. Các từ khoá tiếng Anh dùng để tìm tài liệu.

D1, monolith hay microservices:
- Microservices là gì, giải quyết được vấn đề gì, và phải trả giá gì: gọi nhau qua mạng, dữ liệu phân tán, deploy và giám sát nhiều service.
- Những điều kiện một nhóm cần có trước khi tách được microservices (deploy tự động, giám sát, tự động phục hồi).
- Modular monolith: một ứng dụng nhưng chia module có ranh giới rõ, và cách giữ các ranh giới đó không bị phá.
- Cách xác định ranh giới giữa các phần nghiệp vụ, và quan hệ giữa cấu trúc nhóm với cấu trúc hệ thống.
- "Distributed monolith" là gì và vì sao nó tệ hơn cả monolith lẫn microservices.
- Từ khoá: modular monolith, bounded context, Conway's law, distributed monolith
- Câu hỏi: Microservices giải quyết vấn đề gì? (Gợi ý: phần lớn là vấn đề tổ chức nhóm.) Dự án này có vấn đề đó không? Nếu sau này phải tách, module nào tách trước và vì sao?

D2 và D3, Postgres và tìm kiếm trong Postgres so với Elasticsearch:
- Full-text search trong Postgres hoạt động thế nào: tách văn bản thành từ khoá, chấm điểm độ liên quan.
- Tìm kiếm chịu lỗi chính tả bằng so khớp trigram, và loại chỉ mục nào giúp các truy vấn này nhanh (GIN, GiST).
- Elasticsearch lưu và tìm dữ liệu thế nào (inverted index), và vì sao dữ liệu mới ghi không tìm thấy được ngay.
- Vấn đề khi phải ghi cùng một dữ liệu vào hai hệ thống (dual write): một bên thành công, một bên lỗi thì sao.
- Từ khoá: Postgres full text search, tsvector, pg_trgm, trigram similarity, GIN index, inverted index, dual write problem
- Câu hỏi: Nếu dùng Elasticsearch, làm sao giữ nó khớp với Postgres, và đồng bộ lỗi thì sao? Dữ liệu lớn tới đâu hoặc truy vấn kiểu gì thì Postgres không còn đủ?

D4, Redis làm cache:
- Các cách lưu xuống đĩa của Redis và mỗi cách có thể mất bao nhiêu dữ liệu khi máy chết.
- Redis làm gì khi hết bộ nhớ (các chính sách loại bỏ key).
- Các kiểu dùng cache: cache-aside, write-through, write-behind, và ưu nhược điểm của từng kiểu.
- Các vấn đề thường gặp với cache: nhiều request cùng đổ vào database khi cache hết hạn, nhiều key hết hạn cùng lúc, request liên tục cho dữ liệu không tồn tại.
- Từ khoá: Redis persistence RDB AOF, eviction policy, cache-aside, cache stampede, TTL jitter, negative caching
- Câu hỏi: Vì sao không giữ dữ liệu quan trọng chỉ trong Redis? Dữ liệu nào trong dự án này được phép mất?

D5, hàng đợi job trong Postgres:
- Cách nhiều worker cùng lấy job từ một bảng mà không lấy trùng nhau (khoá dòng và bỏ qua dòng đang bị khoá).
- Vì sao hàng đợi thường chỉ đảm bảo "giao ít nhất một lần", và vì sao điều đó bắt job phải chạy lại được mà không gây hậu quả (idempotent).
- Cách phát hiện worker đã chết và trả job về hàng đợi (lease, visibility timeout).
- Outbox pattern: ghi dữ liệu và ghi sự kiện trong cùng một transaction để không bao giờ mất sự kiện.
- Từ khoá: SELECT FOR UPDATE SKIP LOCKED, at-least-once delivery, idempotency, visibility timeout, lease, transactional outbox, dual write
- Câu hỏi: Nếu dùng RabbitMQ, làm sao đảm bảo việc ghi dữ liệu và gửi job cùng thành công hoặc cùng thất bại? Postgres làm hàng đợi chịu được bao nhiêu job mỗi giây trước khi thành vấn đề?

D6, object storage, presigned URL và CDN:
- Object storage khác ổ đĩa của máy chủ thế nào, và vì sao file lớn nên nằm ở đó.
- Presigned URL: cho trình duyệt upload hoặc tải file trực tiếp từ storage mà không đi qua API, có giới hạn thời gian và kích thước.
- Upload nhiều phần (multipart) cho file lớn.
- CDN cache file thế nào, các header điều khiển cache, và tỉ lệ cache hit ảnh hưởng tới chi phí và tải máy chủ ra sao.
- Phí băng thông tải xuống (egress) của các nhà cung cấp storage, và điều khoản của Cloudflare về phục vụ video qua CDN.
- Từ khoá: object storage, S3 presigned URL, multipart upload, Cache-Control, CDN cache hit ratio, egress cost, Cloudflare R2
- Câu hỏi: Vì sao API không nên tự truyền byte video? Nếu CDN không cache được video thì chi phí tăng thế nào?

D7, HLS và DRM:
- HLS hoạt động thế nào: video cắt thành nhiều đoạn nhỏ, file playlist liệt kê các đoạn, trình phát tải lần lượt.
- Adaptive bitrate: mã hoá một video ở nhiều mức chất lượng, trình phát tự đổi mức theo tốc độ mạng.
- Mã hoá AES-128 trong HLS: khoá được lấy từ đâu, và trình phát dùng khoá ra sao.
- DRM thật (Widevine, FairPlay) khác DRM-lite ở điểm nào, và vì sao DRM thật cần giấy phép.
- Từ khoá: HLS playlist segment, adaptive bitrate, ABR ladder, HLS AES-128 EXT-X-KEY, Widevine, FairPlay, EME
- Câu hỏi: DRM-lite chặn được ai và không chặn được ai? Vì sao vẫn đáng làm?

D8 và D11, một máy chủ và không Kubernetes:
- Mở rộng theo chiều dọc (máy mạnh hơn) và chiều ngang (thêm máy), và mỗi cách phù hợp khi nào.
- Điểm lỗi duy nhất (single point of failure) là gì, và hệ thống này có những điểm nào.
- Kubernetes giải quyết vấn đề gì, và chi phí vận hành của nó là gì.
- Các cách deploy không downtime trên một máy (thay lần lượt từng bản, blue-green).
- Từ khoá: vertical scaling, horizontal scaling, single point of failure, Kubernetes, blue-green deployment, rolling deployment
- Câu hỏi: Hai bản API chạy trên cùng một máy chống được lỗi gì, và không chống được lỗi gì? Khi nào Kubernetes mới đáng với chi phí của nó?

D13, thanh toán qua sandbox:
- Luồng thanh toán bằng hosted checkout: server tạo phiên thanh toán, người dùng nhập thẻ trên trang của nhà cung cấp, rồi quay về site.
- Webhook: nhà cung cấp báo kết quả thanh toán cho server qua một request riêng. Cách xác minh request đó đúng là từ nhà cung cấp (chữ ký), và vì sao không được tin vào việc người dùng quay về trang "thanh toán thành công".
- Webhook có thể bị gửi trùng, đến sai thứ tự hoặc đến trễ. Cách xử lý từng trường hợp.
- Vòng đời của một gói đăng ký: đang dùng, thanh toán lỗi, quá hạn, đã huỷ, hết hạn cuối kỳ.
- Đối soát: định kỳ so dữ liệu trong database với dữ liệu bên nhà cung cấp để phát hiện chỗ lệch.
- PCI DSS là gì, và vì sao không để dữ liệu thẻ chạm vào server giúp tránh gần hết các yêu cầu của nó.
- Từ khoá: hosted checkout, payment webhook signature, webhook idempotency, subscription lifecycle, payment reconciliation, PCI DSS SAQ A, Stripe test mode, PayPal sandbox
- Câu hỏi: Nếu webhook "thanh toán thành công" bị mất, người dùng đã trả tiền nhưng không lên Premium thì phát hiện và sửa thế nào? Vì sao không cập nhật Premium ngay khi người dùng quay về từ trang thanh toán?

D14, email:
- Vì sao email gửi từ máy chủ tự dựng hay vào thư rác, và SPF, DKIM, DMARC giúp email được tin cậy thế nào.
- Token trong link xác thực và đặt lại mật khẩu: sinh ngẫu nhiên đủ mạnh, dùng một lần, có hạn, chỉ lưu bản băm.
- Luồng "quên mật khẩu" an toàn: không để lộ email có tài khoản hay không, và đổi mật khẩu xong thì làm gì với các phiên đang đăng nhập.
- Gửi email qua hàng đợi: thử lại khi dịch vụ email lỗi mà không gửi trùng nhiều lần.
- Từ khoá: transactional email, SPF DKIM DMARC, email verification token, password reset best practices, email bounce
- Câu hỏi: Dịch vụ email chết 1 giờ thì người dùng đăng ký trong lúc đó bị ảnh hưởng thế nào? Link đặt lại mật khẩu bị lộ (ví dụ chuyển tiếp nhầm email) thì thiết kế của các bạn giới hạn thiệt hại ra sao?

Nội dung chung, dùng cho toàn bộ Phần B:
- Replication và transaction: các mức cô lập transaction, và những lỗi xảy ra khi nhiều request cùng sửa một dữ liệu (race condition, lost update, write skew).
- Hệ thống phân tán gặp những lỗi gì: mạng chậm hoặc mất gói, đồng hồ lệch nhau, tiến trình bị dừng giữa chừng.
- Xử lý luồng dữ liệu và sự kiện: thứ tự sự kiện, xử lý trùng, gom lô.
- SLO và error budget: cách chọn chỉ số đo, đặt mục tiêu, và dùng phần lỗi còn được phép để quyết định khi nào ưu tiên sửa ổn định.
- Timeout, thử lại với backoff và jitter, và vì sao thử lại sai cách có thể làm sập hệ thống đang yếu.
- Circuit breaker: ngừng gọi một dịch vụ đang lỗi để nó có thời gian hồi phục.
- Idempotency key: cách cho client gửi lại request mà server không xử lý hai lần.
- Phân trang keyset (cursor) so với `OFFSET`, và vì sao `OFFSET` chậm dần ở các trang sau.
- Lưu mật khẩu an toàn: hàm băm chậm (argon2id, bcrypt), salt.
- Các lỗ hổng web phổ biến: injection, XSS, CSRF, kiểm soát quyền truy cập sai, và cách phòng chống từng loại.
- Refresh token rotation và cách phát hiện token bị đánh cắp khi token cũ bị dùng lại.
- Từ khoá: transaction isolation level, race condition, lost update, write skew, SLO error budget, retry backoff jitter, circuit breaker, idempotency key, keyset pagination, argon2id, OWASP Top 10, refresh token rotation reuse detection

## 3. Ngoài phạm vi phiên bản 1

Thanh toán bằng tiền thật, ứng dụng di động, DRM thật, hồ sơ trẻ em, upload từ người dùng, tài khoản khách hoặc demo.

## 4. Các module

Ứng dụng chia thành bảy module. Mỗi module sở hữu dữ liệu của mình, và không module nào được đọc hay ghi bảng của module khác. Các module chỉ gọi nhau qua hàm công khai.

### Module và dữ liệu của từng module

Dưới đây là các bảng cần có và nội dung của chúng. Các bạn tự thiết kế cột, khoá, chỉ mục và ràng buộc. Có thể thêm bảng nếu thiết kế cần, kèm lý do.

identity, người dùng là ai và đăng nhập thế nào:

| Bảng | Chứa gì |
|---|---|
| accounts | Mỗi tài khoản một dòng: thông tin đăng nhập, vai trò (viewer hoặc admin), email đã xác thực chưa, thời điểm tạo. |
| profiles | Các hồ sơ trong một tài khoản, ít nhất 1 và nhiều nhất 3. |
| refresh_tokens | Các phiên đăng nhập dài hạn, lưu sao cho lộ database cũng không lộ phiên dùng được. |
| email_tokens | Token trong link xác thực email và link đặt lại mật khẩu: loại token, hạn dùng, đã dùng chưa. Chỉ lưu bản băm. |
| audit_log | Sự kiện liên quan tới bảo mật: đăng nhập, đăng nhập sai, phát hiện token bị đánh cắp, đặt lại mật khẩu, thao tác của admin. |

billing, gói đăng ký và thanh toán:

| Bảng | Chứa gì |
|---|---|
| subscriptions | Gói hiện tại của mỗi tài khoản (Free hoặc Premium), trạng thái, kỳ thanh toán hiện tại, và mã tham chiếu bên nhà cung cấp thanh toán. |
| payment_events | Mỗi webhook đã nhận từ nhà cung cấp, dùng để bỏ qua webhook trùng và để tra lại khi có sự cố. |

catalog, danh mục phim:

| Bảng | Chứa gì |
|---|---|
| movies | Mỗi phim: tên, mô tả, năm, điểm, hình ảnh, trailer, và phim có phát được trên site không. |
| genres | Danh sách thể loại. |
| movie_genres | Phim nào thuộc thể loại nào. |
| lists | Các hàng phim dựng sẵn trên trang chủ (Trending, Popular…) và lần cuối lấy mới từ TMDB. |

search, tìm phim theo chữ:

| Bảng | Chứa gì |
|---|---|
| documents | Bản sao của mỗi phim ở dạng để tìm kiếm, tự cập nhật khi catalog thay đổi. |

media, file video và quá trình xử lý:

| Bảng | Chứa gì |
|---|---|
| assets | Mỗi video được upload và trạng thái của nó (`pending_upload`, `uploaded`, `processing`, `ready`, `failed`, `abandoned`), kèm lỗi nếu có. |
| encryption_keys | Khoá mã hoá của từng video; bản thân khoá cũng được mã hoá trong database. Chỉ cần nếu làm B10. |

playback, ai đang xem lúc này: không bắt buộc có bảng. Đây là dữ liệu ngắn hạn, các bạn quyết định để nó ở đâu.

activity, mỗi hồ sơ đã làm gì:

| Bảng | Chứa gì |
|---|---|
| progress | Mỗi hồ sơ đã xem tới đâu trong mỗi phim. |
| my_list | Các phim mỗi hồ sơ đã lưu. |

Hạ tầng dùng chung, không thuộc module nào:

| Bảng | Chứa gì |
|---|---|
| jobs | Việc chạy nền đang chờ (ví dụ "chuyển đổi video này"), có theo dõi số lần thử lại và lỗi. |

### Quy tắc cho mọi bảng

- ID không đoán được, tức là không dùng 1, 2, 3… (cơ bản, bắt buộc)
- Mọi danh sách API trả về đều phân trang. (cơ bản, bắt buộc)
- Phân trang vẫn nhanh ở trang thứ 10.000, điều mà `OFFSET` thông thường không làm được. (nâng cao, bắt buộc)

## 5. Khi có sự cố

Với mỗi thành phần, phải có câu trả lời bằng văn bản cho câu hỏi "nó chết thì sao?". Các câu trả lời bắt buộc:

| Thứ bị hỏng | Điều phải xảy ra |
|---|---|
| TMDB chết hoặc chậm | Người dùng không nhận ra, vì họ vẫn thấy dữ liệu tốt gần nhất. TMDB không bao giờ được gọi trong lúc người dùng đang chờ. |
| Mất Redis | Không mất dữ liệu quan trọng. Có thể mất tối đa khoảng 30 giây tiến độ xem, và giới hạn thiết bị bị đặt lại; cả hai đều chấp nhận được. |
| Worker chết giữa chừng | Worker khác nhận job sau đó. Job chỉ hoàn thành một lần, không để lại output trùng hay dở dang. |
| Chuyển đổi video lỗi | Thử lại vài lần, sau đó đánh dấu lỗi để admin thấy, và dọn các file dở dang. |
| Một trong hai bản API chết | Site vẫn chạy trên bản còn lại. Hai bản này nằm trên cùng một máy, nên chỉ chống được trường hợp một tiến trình bị crash; nếu cả máy chủ chết thì site chết. README phải ghi rõ điều này. |
| Dịch vụ email chết | Đăng ký và các chức năng khác vẫn chạy. Email nằm chờ trong hàng đợi, được gửi khi dịch vụ sống lại, và không bị gửi trùng. |
| Nhà cung cấp thanh toán chết | Người đang dùng Premium vẫn xem bình thường. Người bấm nâng cấp thấy thông báo lỗi rõ ràng và có thể thử lại sau. |
| Webhook thanh toán bị mất hoặc đến trễ | Trạng thái gói cuối cùng vẫn đúng, nhờ nhà cung cấp gửi lại webhook và nhờ đối soát (B20). |

Mỗi dòng trong bảng cần có test chứng minh (xem B15).

## 6. Phần A: cơ bản

Làm xong Phần A là có một website xem phim chạy được, có test, đủ để demo.

### A1. Đăng ký, đăng nhập (bắt buộc)

Yêu cầu:
- Đăng ký và đăng nhập bằng email và mật khẩu. Mật khẩu băm bằng thuật toán chậm dành riêng cho mật khẩu, ví dụ argon2id hoặc bcrypt.
- Access token sống khoảng 10 phút, cộng một phiên "ghi nhớ đăng nhập" dài hạn.
- Phiên dài hạn nằm trong cookie mà JavaScript không đọc được.
- Có nút "Log out".
- Có hai vai trò viewer và admin. Admin chỉ được tạo bằng dòng lệnh, không bao giờ qua API.
- Đăng ký tạo tài khoản và hồ sơ đầu tiên trong cùng một transaction.
- Thông báo lỗi khi đăng nhập hay đăng ký không để lộ email đã có tài khoản hay chưa.
- Giới hạn số lần thử theo IP và theo tài khoản.

Nghiệm thu:
- Test: gọi API để tự nâng mình lên admin thì bị từ chối.
- Test: thử đăng nhập quá giới hạn thì bị chặn.

### A2. Hồ sơ và My List (bắt buộc)

Yêu cầu:
- Tạo, đổi tên, liệt kê và xoá hồ sơ trong một tài khoản.
- Mỗi tài khoản có tối đa 3 hồ sơ và luôn giữ ít nhất 1, nên không xoá được hồ sơ cuối cùng.
- Mỗi hồ sơ có My List, tiến độ xem và hàng "Continue Watching" riêng. Hồ sơ cùng tài khoản không thấy dữ liệu của nhau.
- Xoá hồ sơ thì xoá luôn danh sách và tiến độ của hồ sơ đó.
- Thêm, liệt kê và xoá phim trong My List.
- Không ai xem hay sửa được hồ sơ và danh sách của tài khoản khác, kể cả khi đoán ID.

Nghiệm thu:
- Tạo hồ sơ thứ 4 thì bị từ chối.
- Xoá hồ sơ duy nhất thì bị từ chối.
- Với mọi endpoint có dữ liệu riêng, user A truy cập dữ liệu của user B đều bị từ chối.

### A3. Duyệt danh mục phim (bắt buộc)

Yêu cầu:
- Có trang chủ với các hàng phim, trang chi tiết phim và danh sách theo thể loại.
- Trang công khai, giống nhau với mọi người, phải để Cloudflare cache được.
- Trang cá nhân (My List, Continue Watching) không bao giờ được Cloudflare cache hay dùng chung giữa người dùng.
- Ứng dụng tự cache dữ liệu (cache-aside) để phần lớn request không chạm vào database.
- Các mục cache không hết hạn cùng một lúc; cộng thêm một khoảng ngẫu nhiên (jitter) vào TTL.
- Request cho phim không tồn tại không chạm database mỗi lần (negative cache).
- Admin sửa phim thì người dùng sớm thấy thay đổi. Các bạn tự định nghĩa "sớm" là bao lâu và ghi lại.

Nghiệm thu:
- Test: response của trang cá nhân có header cấm cache, response của trang công khai có header cho phép cache.
- Test: sau khi admin sửa phim, thay đổi hiện ra trong khoảng thời gian đã định nghĩa.

### A4. Lấy dữ liệu phim từ TMDB (bắt buộc)

Yêu cầu:
- Một job chạy định kỳ chép danh sách và chi tiết phim từ TMDB vào database.
- Mỗi lần gọi TMDB có timeout và số lần thử lại có giới hạn.
- Không vượt giới hạn tốc độ (rate limit) của TMDB.
- Không bao giờ hiển thị HTML lấy từ TMDB nguyên trạng.

Nghiệm thu:
- Test: TMDB trả lỗi thì job ghi log lỗi, và dữ liệu cũ vẫn còn nguyên.

### A5. Tìm kiếm (bắt buộc)

Yêu cầu:
- Tìm theo tên và mô tả, chịu được lỗi chính tả, dùng Postgres (D3).
- Kết quả phân trang như mọi danh sách khác.
- Khi phim được tạo, sửa hay xoá, bản tìm kiếm cập nhật trong cùng transaction.

Nghiệm thu:
- Tìm "intersteller" ra "Interstellar".
- Test: sửa tên phim xong, tìm ngay theo tên mới là ra.

### A6. Upload và chuyển đổi video, chỉ admin (bắt buộc)

Yêu cầu:
- Admin upload thẳng lên R2 bằng presigned URL, không đi qua API. Có giới hạn kích thước, và URL có hạn dùng.
- Sau khi upload, worker chuyển video sang HLS với vài mức chất lượng, cao nhất 1080p.
- Video đi qua các trạng thái ở §4 và chỉ chuyển giữa các trạng thái hợp lệ.
- Chuyển đổi xong thì video chuyển sang `ready` và phim chuyển sang trạng thái phát được (playable) trong cùng một lúc.
- Upload chưa hoàn thành sau 24 giờ thì bị dọn.
- FFmpeg chạy có giới hạn thời gian và bộ nhớ, trong container không chạy bằng root.

Nghiệm thu:
- Unit test: chuyển trạng thái sai, ví dụ từ `failed` sang `ready`, thì bị từ chối.
- Test: upload quá 24 giờ chưa xong thì bị chuyển sang `abandoned` và file bị xoá.

### A7. Xem phim và xem tiếp (bắt buộc)

Yêu cầu:
- Trình phát HLS tự đổi chất lượng theo mạng.
- Tài khoản Free chỉ xem được trailer. Phim đầy đủ chỉ dành cho tài khoản Premium đang còn hiệu lực.
- Trước khi phát phim, server kiểm tra người dùng đã đăng nhập, email đã xác thực, tài khoản đang là Premium, hồ sơ thuộc tài khoản này, và phim phát được. Kiểm tra này nằm ở server; ẩn nút Play trên giao diện là không đủ.
- Trình phát gửi vị trí đang xem mỗi 10 giây. Người dùng quay lại thì phim chạy tiếp từ vị trí mới nhất.

Nghiệm thu:
- Test end-to-end: đăng ký, xác thực email, nâng cấp Premium bằng thẻ test, duyệt phim, phát, rời đi, quay lại, và phim chạy tiếp đúng chỗ.
- Test: tài khoản Free gọi thẳng API xin quyền phát phim đầy đủ thì bị từ chối.

### A8. API nói chung (bắt buộc)

- Mọi lỗi trả về cùng một định dạng.
- Có hai health endpoint: một cho biết ứng dụng còn sống, một cho biết ứng dụng sẵn sàng (kết nối được database và Redis).
- Endpoint metrics không truy cập được từ internet.
- Người dùng tự xoá được tài khoản của mình, kéo theo hồ sơ, danh sách, tiến độ và phiên đăng nhập; gói Premium đang chạy được huỷ bên nhà cung cấp thanh toán. Site thu thập email nên cần một trang quyền riêng tư ngắn.
- Các bạn tự thiết kế route.

### A9. Chạy dự án (bắt buộc)

- Ở máy local, một lệnh khởi động tất cả: hai bản API, worker, database, Redis, storage, proxy và monitoring. Một lệnh seed nạp dữ liệu mẫu và một video mẫu. Ở local, email được gửi vào một hộp thư giả chạy trong Docker để xem được nội dung, không gửi ra ngoài.
- CI trên GitHub Actions chạy lint, test, build, quét secret, quét lỗ hổng của thư viện và image.
- Deploy lên máy chủ bằng pipeline. Ở Phần A được phép downtime ngắn.
- Backup database mỗi đêm, lưu ngoài máy chủ, giữ 7 ngày, và đã thử khôi phục thật. Ghi lại ngày thử và kết quả.

### A10. Giám sát cơ bản (bắt buộc)

- Log dạng JSON có request ID, không bao giờ chứa mật khẩu hay token.
- Metrics gồm tốc độ và lỗi theo endpoint, tỉ lệ cache hit, độ dài hàng đợi job, số job lỗi, số kết nối database, số luồng đang phát, số email gửi thành công và thất bại, và số webhook thanh toán nhận được và xử lý lỗi.
- Có một dashboard.
- Có cảnh báo khi tỉ lệ lỗi cao, job dồn ứ, ổ đĩa sắp đầy, webhook thanh toán xử lý lỗi, và khi chi phí R2 sắp vượt ngân sách.

### A11. Email xác thực và đặt lại mật khẩu (bắt buộc)

Yêu cầu:
- Đăng ký xong, người dùng nhận email có link xác thực. Chưa xác thực thì vẫn duyệt phim và xem trailer được, nhưng chưa nâng cấp Premium được.
- Có nút gửi lại email xác thực, có giới hạn số lần gửi.
- "Forgot password": người dùng nhập email và luôn nhận cùng một thông báo, dù email có tài khoản hay không. Nếu có tài khoản, một email đặt lại mật khẩu được gửi đi.
- Token trong link sinh ngẫu nhiên đủ mạnh, chỉ dùng được một lần, có hạn (link xác thực khoảng 24 giờ, link đặt lại mật khẩu khoảng 30 phút), và chỉ lưu bản băm trong database.
- Đặt lại mật khẩu thành công thì mọi phiên đăng nhập của tài khoản bị thu hồi, và sự kiện được ghi vào audit log.
- Email luôn được gửi qua hàng đợi job (D14). Request đăng ký không chờ email gửi xong.
- Tên miền gửi email có cấu hình SPF, DKIM và DMARC.

Nghiệm thu:
- Test: link xác thực dùng lần thứ hai, hoặc dùng sau khi hết hạn, thì bị từ chối.
- Test: "Forgot password" với email không tồn tại trả về đúng response như với email có tồn tại.
- Test: sau khi đặt lại mật khẩu, refresh token cũ không dùng được nữa.
- Test: dịch vụ email trả lỗi thì đăng ký vẫn thành công, và email được gửi khi dịch vụ hoạt động lại.

### A12. Gói Premium và thanh toán sandbox (bắt buộc)

Yêu cầu:
- Có hai gói. Free: chỉ xem trailer. Premium: xem phim đầy đủ, tối đa 1080p, cùng lúc trên tối đa 2 thiết bị (B8).
- Người dùng nâng cấp qua hosted checkout của nhà cung cấp thanh toán ở chế độ sandbox (D13). Dữ liệu thẻ không bao giờ đi qua server của chúng ta.
- Premium chỉ được kích hoạt khi server nhận webhook "thanh toán thành công" đã xác minh chữ ký, không kích hoạt dựa vào việc người dùng quay về trang thành công.
- Webhook không có chữ ký hợp lệ bị từ chối.
- Người dùng tự huỷ được Premium. Huỷ xong vẫn dùng Premium tới hết kỳ đã trả, sau đó về Free.
- Gói đăng ký chỉ chuyển giữa các trạng thái hợp lệ (ví dụ: đang dùng, thanh toán lỗi, đã huỷ chờ hết kỳ, hết hạn).
- Mọi trang có nút thanh toán hiển thị banner rõ ràng: đây là chế độ test, dùng thẻ test, không nhập thẻ thật. Banner ghi sẵn số thẻ test.

Nghiệm thu:
- Test: webhook giả mạo (sai chữ ký) bị từ chối và không đổi trạng thái gói.
- Test end-to-end: thanh toán bằng thẻ test, nhận webhook, tài khoản lên Premium và xem được phim đầy đủ.
- Test: huỷ Premium, tới cuối kỳ tài khoản về Free và không xem được phim đầy đủ nữa.
- Unit test: chuyển trạng thái gói sai thì bị từ chối.

## 7. Phần B: nâng cao

Phần B là những gì cho thấy hệ thống chịu được tải, chịu được lỗi và khó bị tấn công, kèm bằng chứng.

### B1. Chống cache stampede (bắt buộc)

Khi một mục cache được truy cập nhiều hết hạn, hàng nghìn request có thể cùng lúc đổ vào database. Thiết kế phải ngăn việc này.

Nghiệm thu:
- 1.000 request đồng thời cho một phim chưa có trong cache chỉ gây ra đúng một truy vấn database.

### B2. TMDB chết, người dùng không bị ảnh hưởng (bắt buộc)

Yêu cầu:
- Có circuit breaker: TMDB lỗi liên tục thì ngừng gọi một thời gian.
- Thử lại có backoff và jitter.

Nghiệm thu:
- Cố tình làm hỏng TMDB trong lúc chạy load test, và không có lỗi nào tới người dùng.

### B3. Hàng đợi job đáng tin (bắt buộc)

Yêu cầu:
- Việc ghi nhận "upload xong" và việc tạo job chuyển đổi cùng thành công hoặc cùng thất bại. Job không bao giờ bị mất, và không có job nào cho một upload chưa được ghi nhận.
- Chạy một job hai lần cho kết quả như chạy một lần (idempotent).
- Worker chết thì sau một khoảng thời gian, worker khác nhận lại job.
- Job lỗi được thử lại vài lần, sau đó bị đánh dấu lỗi, và file dở dang được dọn.

Nghiệm thu:
- Test nhiều worker tranh nhau job: mỗi job chỉ được làm một lần.
- Test giết worker giữa chừng: job vẫn hoàn thành và không có output trùng.

### B4. Chống đánh cắp phiên đăng nhập (bắt buộc)

Yêu cầu:
- Mỗi lần dùng, phiên dài hạn được đổi sang token mới (refresh token rotation).
- Nếu một token cũ đã dùng rồi lại xuất hiện, coi như token đã bị đánh cắp: đăng xuất mọi phiên sinh ra từ lần đăng nhập đó và ghi vào audit log.
- Có nút "Log out of all devices".

Nghiệm thu:
- Test dùng lại một token cũ, sau đó mọi phiên của lần đăng nhập đó bị thu hồi.

### B5. Giới hạn hồ sơ khi có request đồng thời (bắt buộc)

Giới hạn 3 hồ sơ vẫn phải đúng khi nhiều request "tạo hồ sơ" tới cùng lúc.

Nghiệm thu:
- Gửi đồng thời 10 request tạo hồ sơ cho một tài khoản đang có 2 hồ sơ: đúng 1 request thành công.

### B6. Ghi tiến độ xem khi tải lớn (bắt buộc)

Ở quy mô mục tiêu, trình phát gửi khoảng 5.000 lần ghi mỗi giây, quá nhiều để ghi từng dòng vào Postgres. Cách xử lý thường gọi là write-behind.

Yêu cầu:
- Nhận các lần ghi thật nhanh rồi lưu vào Postgres theo lô.
- Hai báo cáo tới sai thứ tự thì báo cáo mới hơn được giữ.
- Khi xem tiếp, vị trí hiện ra là vị trí mới nhất, kể cả khi nó chưa vào Postgres.
- Khi crash, mất tối đa khoảng 30 giây tiến độ là chấp nhận được, mất nhiều hơn thì không.

Nghiệm thu:
- Load test ở 5.000 lần ghi mỗi giây: mọi lần ghi đều được nhận, 95% request trả lời dưới 50 ms, và database chỉ thấy các lần ghi theo lô.

### B7. Tự động kiểm tra ranh giới module (bắt buộc)

Một test trong CI sẽ fail nếu module này truy cập phần nội bộ hoặc bảng của module khác (§4).

Nghiệm thu:
- Cố tình thêm một chỗ truy cập sai ranh giới thì CI báo đỏ.

### B8. Giới hạn thiết bị (bắt buộc)

Yêu cầu:
- Mỗi tài khoản Premium xem phim cùng lúc trên tối đa 2 thiết bị.
- Quyền phát (playback session) ngắn hạn, và được gia hạn khi người dùng còn đang xem. Gói hết hạn thì không gia hạn được nữa.

Nghiệm thu:
- Thiết bị thứ ba cùng tài khoản bị từ chối.
- Thiết bị đã tắt trình phát thì sau khi playback session hết hạn, một thiết bị khác vào xem được.

### B9. Webhook thanh toán đáng tin (bắt buộc)

Yêu cầu:
- Cùng một webhook gửi tới nhiều lần chỉ được xử lý một lần (dựa vào mã sự kiện, lưu trong `payment_events`).
- Webhook đến sai thứ tự không làm trạng thái gói đi lùi. Ví dụ: "đã huỷ" đến trước "đã gia hạn" của kỳ cũ thì kết quả vẫn là đã huỷ.
- Server trả lời webhook nhanh và xử lý phần nặng ở chế độ chạy nền, để nhà cung cấp không coi là timeout rồi gửi lại.
- Xử lý webhook lỗi thì trả mã lỗi để nhà cung cấp gửi lại, và không để lại trạng thái dở dang.

Nghiệm thu:
- Test: gửi cùng một webhook 5 lần, tài khoản chỉ được kích hoạt Premium một lần và audit log chỉ có một bản ghi.
- Test: gửi hai webhook theo thứ tự ngược, trạng thái cuối cùng vẫn đúng.

### B10. Video mã hoá, chỉ người được phép mới xem được (điểm cộng)

Yêu cầu:
- CDN cache được các đoạn video, nhưng người không được phép lấy về cũng không xem được: video được mã hoá, và chỉ viewer đã đăng nhập, có playback session hợp lệ mới lấy được khoá.
- Khoá không bao giờ được cache và có rate limit.
- Khoá lưu trong database ở dạng đã mã hoá.
- README ghi thẳng rằng đây là "DRM-lite": người dùng đã đăng nhập mà quyết tâm thì vẫn trích xuất được video.

Nghiệm thu:
- Request lấy khoá mà không có playback session hợp lệ thì bị từ chối.

### B11. Chống dò email và brute-force nâng cao (điểm cộng)

Yêu cầu:
- Thời gian phản hồi khi đăng nhập hay đăng ký không để lộ email đã có tài khoản hay chưa.
- Đăng nhập sai liên tiếp thì phản hồi chậm dần.
- Có CAPTCHA (Cloudflare Turnstile) khi đăng ký và sau 3 lần đăng nhập sai.

Nghiệm thu:
- Test thời gian: đăng nhập bằng email không tồn tại mất khoảng thời gian tương đương đăng nhập sai mật khẩu.

### B12. Khoá chặt FFmpeg (điểm cộng)

Chạy FFmpeg trên file không rõ nguồn là nguy hiểm. Ngoài các giới hạn ở A6, tiến trình chuyển đổi còn phải bị cắt mạng, giới hạn CPU, và không đọc được file nằm ngoài thư mục làm việc của nó.

Nghiệm thu:
- Test: tiến trình chuyển đổi không kết nối được ra ngoài và không đọc được file ngoài thư mục làm việc.

### B13. Outbox cho các việc chạy sau (điểm cộng)

Những thay đổi phải khớp ngay, như bản tìm kiếm ở A5, vẫn làm trong cùng transaction. Những việc có thể làm sau, như xoá cache, tính lại gợi ý hay ghi thống kê, thì đi qua outbox: sự kiện được ghi cùng transaction với thay đổi, rồi một tiến trình chạy nền xử lý nó.

Nghiệm thu:
- Test: crash sau khi commit nhưng trước khi xử lý sự kiện. Khởi động lại thì sự kiện vẫn được xử lý, và hiệu ứng chỉ xảy ra một lần.

### B14. Gửi lại request an toàn bằng idempotency key (điểm cộng)

Client có thể gửi lại request khi mạng chập chờn, và việc gửi lại đó phải an toàn.

Nghiệm thu:
- Test: gửi cùng một request tạo hai lần với cùng idempotency key thì chỉ tạo một bản ghi, và cả hai lần nhận cùng một response.

### B15. Test sự cố trong CI (điểm cộng)

Mỗi dòng trong bảng ở §5 có một test tự động cố tình làm hỏng thành phần đó, ví dụ bằng Toxiproxy hoặc dừng container, rồi kiểm tra hệ thống phản ứng đúng như đã hứa.

### B16. Tracing qua toàn bộ hệ thống (điểm cộng)

Theo dõi được một request đi qua API, Redis, Postgres và worker, ví dụ bằng OpenTelemetry. README có ảnh chụp một trace thật.

### B17. Mục tiêu dịch vụ (SLO) và error budget (điểm cộng)

Định nghĩa 3 hoặc 4 SLO và hiển thị chúng trên dashboard cùng phần error budget còn lại. Gợi ý:

| SLO | Mục tiêu gợi ý |
|---|---|
| Trang chủ | 95% request dưới 100 ms |
| Bắt đầu phát (tạo playback session và lấy playlist, tính phía server) | 95% dưới 300 ms |
| Ghi tiến độ | 95% dưới 50 ms |
| Tỉ lệ thành công | 99,5% request không bị lỗi 5xx trong 30 ngày |

### B18. Deploy không downtime (điểm cộng)

- Deploy lên máy chủ mà không có downtime, ví dụ bằng cách thay lần lượt từng bản API.
- Migration database phải chạy được trong lúc bản cũ và bản mới của ứng dụng cùng chạy (expand/contract migration).

Nghiệm thu:
- Chạy load test liên tục trong lúc deploy, và không request nào lỗi.

### B19. Gợi ý phim, "You may like this" (điểm cộng)

Yêu cầu nếu làm:
- Gợi ý tính theo hồ sơ, không tính theo tài khoản.
- Mỗi gợi ý có một lý do ngắn, ví dụ "Because you watched Sintel".
- Không gợi ý phim mà hồ sơ đã xem xong hoặc đã có trong danh sách.
- Hồ sơ mới chưa có lịch sử vẫn có một hàng gợi ý hợp lý, ví dụ phim phổ biến.
- Trang chủ không được chậm đi. Trang chủ chung vẫn giống nhau với mọi người để Cloudflare cache được, còn hàng gợi ý tải riêng như một request cá nhân.
- Nếu việc tính gợi ý chậm, tính trước ở chế độ chạy nền.
- Phần gợi ý lỗi thì trang chủ vẫn chạy, chỉ là hàng gợi ý không hiện.

Nghiệm thu:
- Hai hồ sơ cùng tài khoản, lịch sử xem khác nhau, nhận gợi ý khác nhau.
- Tốc độ và tỉ lệ cache hit của trang chủ không giảm.
- Tắt hoặc làm hỏng phần gợi ý thì trang chủ vẫn chạy.

### B20. Đối soát thanh toán (điểm cộng)

Một job chạy định kỳ so trạng thái gói trong database với trạng thái bên nhà cung cấp thanh toán, tự sửa chỗ lệch, và ghi lại mỗi lần sửa.

Nghiệm thu:
- Test: xoá một webhook "thanh toán thành công" khỏi luồng xử lý (giả lập webhook bị mất), chạy job đối soát, và tài khoản lên Premium đúng.

## 8. Danh sách bảo mật

Mục nào cũng phải được xử lý và chứng minh bằng test hoặc ghi chú.

| Mục | Mức | Loại |
|---|---|---|
| Brute-force và credential stuffing: giới hạn số lần thử (A1) | Cơ bản | Bắt buộc |
| Brute-force: phản hồi chậm dần và CAPTCHA (B11) | Nâng cao | Điểm cộng |
| Lộ email đã đăng ký qua nội dung thông báo (A1) | Cơ bản | Bắt buộc |
| Lộ email đã đăng ký qua thời gian phản hồi (B11) | Nâng cao | Điểm cộng |
| Token bị đánh cắp (B4) | Nâng cao | Bắt buộc |
| Cross-site request forgery (CSRF) | Cơ bản | Bắt buộc |
| Cross-site scripting: Content Security Policy chặt, không hiển thị HTML từ TMDB nguyên trạng | Cơ bản | Bắt buộc |
| Người dùng đọc dữ liệu của nhau (A2) | Cơ bản | Bắt buộc |
| Người dùng tự nâng mình lên admin (A1) | Cơ bản | Bắt buộc |
| SQL injection: chỉ dùng truy vấn tham số hoá, có lint rule kiểm tra | Cơ bản | Bắt buộc |
| File video độc hại: giới hạn cơ bản (A6) | Cơ bản | Bắt buộc |
| File video độc hại: sandbox đầy đủ (B12) | Nâng cao | Điểm cộng |
| Lạm dụng băng thông và hoá đơn bất ngờ: CDN cache, chỉ Premium xem phim đầy đủ, giới hạn thiết bị, cảnh báo ngân sách (A3, A10, A12, B8) | Nâng cao | Bắt buộc |
| Xem phim đầy đủ mà không trả tiền: kiểm tra gói ở server (A7, A12) | Cơ bản | Bắt buộc |
| Webhook thanh toán giả mạo: xác minh chữ ký (A12) | Cơ bản | Bắt buộc |
| Dữ liệu thẻ: không bao giờ đi qua server, chỉ dùng hosted checkout (D13) | Cơ bản | Bắt buộc |
| Người dùng nhập thẻ thật vào site demo: banner chế độ test trên mọi trang có thanh toán (A12) | Cơ bản | Bắt buộc |
| Token trong email bị lộ hoặc dùng lại: dùng một lần, có hạn, chỉ lưu bản băm (A11) | Cơ bản | Bắt buộc |
| Lộ email đã đăng ký qua "Forgot password" (A11) | Cơ bản | Bắt buộc |
| Dùng chức năng gửi email để spam người khác: giới hạn số lần gửi (A11) | Cơ bản | Bắt buộc |
| Secret không bao giờ nằm trong repo, có quét secret trong CI | Cơ bản | Bắt buộc |
| Thư viện và image có lỗ hổng: quét trong CI, container không chạy bằng root | Cơ bản | Bắt buộc |
| Quét bảo mật tự động trong CI, ví dụ OWASP ZAP baseline | Cơ bản | Điểm cộng |
| Mất dữ liệu: backup mỗi đêm ra ngoài máy chủ, giữ 7 ngày, đã thử khôi phục (A9) | Cơ bản | Bắt buộc |
| Công cụ nội bộ (metrics, dashboard, storage console, database) không truy cập được từ internet | Cơ bản | Bắt buộc |
| Header bảo mật chuẩn, CORS chỉ cho phép tên miền của mình | Cơ bản | Bắt buộc |

## 9. Bằng chứng

Các loại test bắt buộc:

- Unit test cho logic cốt lõi: vòng đời video, vòng đời gói đăng ký, token trong email, giới hạn số lần thử, hết hạn cache, và việc đổi token nếu làm B4.
- Integration test chạy với Postgres, Redis và object storage thật trong container.
- Test kiến trúc cho quy tắc module (B7).
- Test end-to-end: đăng ký, xác thực email, nâng cấp Premium, duyệt, phát, rời đi, xem tiếp (A7).
- Load test bằng k6, kết quả commit vào repo.

Quy tắc cho số liệu load test:
- Chạy từ một máy riêng, bắn thẳng vào máy chủ chứ không qua Cloudflare, vì Cloudflare sẽ cache hoặc chặn bài test.
- Mỗi con số công bố đều ghi cấu hình máy chủ, tốc độ request và thời gian chạy.
- Công bố tốc độ request ổn định cao nhất đo được mà 95% request vẫn dưới 100 ms. Các con số trong tài liệu này là mục tiêu. Nếu không đạt, công bố số đo thật và nút thắt nằm ở đâu, không bao giờ ghi số mục tiêu thay cho số đo.
- Mỗi lần tối ưu đều có số trước và sau.

Mục tiêu hiệu năng trang chủ (nâng cao, bắt buộc): ở tải ổn định trên máy chủ production, 95% request dưới 100 ms và hơn 95% request được phục vụ từ cache.

## 10. README phải có

- Mỗi khẳng định có link tới test, kết quả load test hoặc dashboard. (cơ bản, bắt buộc)
- Link tới các ghi chú quyết định ở §2. (cơ bản, bắt buộc)
- Ước lượng năng lực cho 1 triệu người dùng và 50.000 người xem cùng lúc: băng thông, tải ghi, cần bao nhiêu bản API. Ghi rõ số nào đo được, số nào ước lượng. (nâng cao, bắt buộc)
- Hệ thống sẽ hỏng ở đâu: khi tải tăng thì thứ gì hỏng trước (một máy chủ, giới hạn ghi của Postgres, băng thông…) và các bạn sẽ thay đổi gì. (nâng cao, bắt buộc)
- Nếu phải tách thành services thì tách module nào trước, theo thứ tự nào, và vì sao. (nâng cao, bắt buộc)
- Ghi công Blender và TMDB. (cơ bản, bắt buộc)
- Hướng dẫn thử site: tạo tài khoản, xác thực email, nâng cấp Premium bằng thẻ test nào. (cơ bản, bắt buộc)

## 11. Những gì các bạn tự quyết

Mọi thứ chưa chốt ở trên là của các bạn, gồm:

- Ngôn ngữ, framework, thư viện, frontend và giao diện
- Cột, khoá, chỉ mục và ràng buộc của bảng
- Route API và cấu trúc request, response
- Cách cache, khoá (lock), nhận job và gom lô
- Nơi lưu dữ liệu ngắn hạn: playback session, rate limit, bộ đệm tiến độ
- Timeout, giới hạn và thời gian cache cụ thể, tinh chỉnh bằng load test
- Nhà cung cấp máy chủ, bố cục dashboard, công cụ test

Với mỗi lựa chọn quan trọng, viết một hoặc hai câu giải thích vì sao trong ghi chú thiết kế. Dự án có quy tắc mọi thành phần phải có lý do tồn tại: thêm một thứ mà không giải thích được thì tính là lỗi, kể cả khi nó chạy được.

## 12. Không bao giờ chấp nhận

- Phim có bản quyền trên site.
- Khẳng định trong README mà không có test hay số đo đi kèm.
- Secret trong repository.
- Trang admin vào được mà không cần đăng nhập.
- Nhận tiền thật, hoặc dữ liệu thẻ đi qua server của chúng ta.
- Cấu hình mà lượng truy cập tăng đột biến có thể đẩy hoá đơn lên không giới hạn.

## 13. Chi phí

Ngoài máy chủ và tên miền, dự án tốn $0:

| Thứ | Chi phí |
|---|---|
| Cloudflare CDN, HTTPS, Turnstile | Miễn phí |
| Thanh toán sandbox (Stripe test mode, PayPal Sandbox hoặc VNPay Sandbox) | Miễn phí, không có giao dịch thật |
| Dịch vụ gửi email | Gói miễn phí của các dịch vụ gửi email phổ biến (vài nghìn email mỗi tháng) là đủ cho demo |
| Cloudflare R2 | Miễn phí tới 10 GB lưu trữ và khoảng 10 triệu lượt đọc mỗi tháng; tải xuống luôn miễn phí. Sáu phim Blender ở 4 mức chất lượng ước tính khoảng 5 GB, cần đo lại sau lần chuyển đổi đầu tiên. |
| TMDB | Miễn phí cho dự án phi thương mại, có ghi công |

R2 đòi thẻ tín dụng kể cả ở gói miễn phí, nên cảnh báo ngân sách R2 là bắt buộc (A10). Trước khi bắt đầu, kiểm tra lại hạn mức gói miễn phí trên trang giá của Cloudflare.

## 14. Bảng tổng hợp

| Mục | Nội dung | Mức | Loại |
|---|---|---|---|
| §2 | Ghi chú quyết định D1 đến D14 | Cơ bản | Bắt buộc |
| A1 | Đăng ký, đăng nhập | Cơ bản | Bắt buộc |
| A2 | Hồ sơ và My List | Cơ bản | Bắt buộc |
| A3 | Duyệt danh mục, cache cơ bản | Cơ bản | Bắt buộc |
| A4 | Đồng bộ TMDB | Cơ bản | Bắt buộc |
| A5 | Tìm kiếm | Cơ bản | Bắt buộc |
| A6 | Upload và chuyển đổi video | Cơ bản | Bắt buộc |
| A7 | Xem phim và xem tiếp | Cơ bản | Bắt buộc |
| A8 | API chung, xoá tài khoản | Cơ bản | Bắt buộc |
| A9 | Chạy dự án, CI, backup | Cơ bản | Bắt buộc |
| A10 | Giám sát cơ bản | Cơ bản | Bắt buộc |
| A11 | Email xác thực và đặt lại mật khẩu | Cơ bản | Bắt buộc |
| A12 | Gói Premium và thanh toán sandbox | Cơ bản | Bắt buộc |
| §4 | Phân trang keyset | Nâng cao | Bắt buộc |
| B1 | Chống cache stampede | Nâng cao | Bắt buộc |
| B2 | TMDB chết, người dùng không bị ảnh hưởng | Nâng cao | Bắt buộc |
| B3 | Hàng đợi job đáng tin | Nâng cao | Bắt buộc |
| B4 | Chống đánh cắp phiên | Nâng cao | Bắt buộc |
| B5 | Giới hạn hồ sơ khi đồng thời | Nâng cao | Bắt buộc |
| B6 | Ghi tiến độ khi tải lớn | Nâng cao | Bắt buộc |
| B7 | Kiểm tra ranh giới module | Nâng cao | Bắt buộc |
| B8 | Giới hạn thiết bị | Nâng cao | Bắt buộc |
| B9 | Webhook thanh toán đáng tin | Nâng cao | Bắt buộc |
| §9 | Load test và mục tiêu trang chủ | Nâng cao | Bắt buộc |
| §10 | Ước lượng năng lực, chỗ hệ thống hỏng, kế hoạch tách services | Nâng cao | Bắt buộc |
| B10 | Video mã hoá (DRM-lite) | Nâng cao | Điểm cộng |
| B11 | Chống dò email qua thời gian phản hồi, CAPTCHA | Nâng cao | Điểm cộng |
| B12 | Sandbox FFmpeg đầy đủ | Nâng cao | Điểm cộng |
| B13 | Outbox | Nâng cao | Điểm cộng |
| B14 | Idempotency key | Nâng cao | Điểm cộng |
| B15 | Test sự cố trong CI | Nâng cao | Điểm cộng |
| B16 | Tracing | Nâng cao | Điểm cộng |
| B17 | SLO và error budget | Nâng cao | Điểm cộng |
| B18 | Deploy không downtime | Nâng cao | Điểm cộng |
| B19 | Gợi ý phim | Nâng cao | Điểm cộng |
| B20 | Đối soát thanh toán | Nâng cao | Điểm cộng |
| §8 | Quét OWASP ZAP | Cơ bản | Điểm cộng |

## 15. Danh sách việc cần làm

Các việc xếp theo thứ tự nên làm. Cột "Cần xong trước" ghi những việc phải hoàn thành trước khi bắt đầu việc đó. Một việc chỉ tính là xong khi có bằng chứng ghi ở cột "Xong khi". Cột "Người làm" và "Trạng thái" để nhóm tự điền (Chưa làm / Đang làm / Xong).

### Giai đoạn 0: tìm hiểu và thiết kế

| # | Việc | Mục | Cần xong trước | Xong khi | Người làm | Trạng thái |
|---|---|---|---|---|---|---|
| 0.1 | Tìm hiểu và viết ghi chú quyết định D1 đến D14 | §2 | | 14 ghi chú trong `docs/decisions/`, đã được review | | |
| 0.2 | Chọn ngôn ngữ, framework, thư viện chính, kèm lý do | §11 | 0.1 | Ghi chú thiết kế có lý do cho từng lựa chọn | | |
| 0.3 | Thiết kế bảng cho cả bảy module: cột, khoá, chỉ mục, ràng buộc | §4 | 0.1 | Sơ đồ dữ liệu đã được review | | |
| 0.4 | Thiết kế API: route, request, response, định dạng lỗi | A8 | 0.3 | Tài liệu API (ví dụ OpenAPI) đã được review | | |
| 0.5 | Viết câu trả lời "nó chết thì sao?" cho mọi thành phần | §5 | 0.3 | Bảng sự cố trong ghi chú thiết kế | | |
| 0.6 | Mở tài khoản: Cloudflare, R2, TMDB, sandbox thanh toán, dịch vụ email | D6, D13, D14 | | Có API key test cho từng dịch vụ, lưu ngoài repo | | |

### Giai đoạn 1: nền tảng

| # | Việc | Mục | Cần xong trước | Xong khi | Người làm | Trạng thái |
|---|---|---|---|---|---|---|
| 1.1 | Docker Compose chạy toàn bộ hệ thống ở local bằng một lệnh | A9 | 0.2 | Một lệnh khởi động hai bản API, worker, Postgres, Redis, storage, proxy, monitoring, hộp thư giả | | |
| 1.2 | Khung ứng dụng chia bảy module, migration database | §4 | 0.3, 1.1 | Migration chạy được, mỗi module có thư mục và hàm công khai riêng | | |
| 1.3 | CI: lint, test, build, quét secret, quét lỗ hổng | A9 | 1.1 | Pipeline xanh trên mỗi pull request | | |
| 1.4 | Test kiến trúc kiểm tra ranh giới module | B7 | 1.2, 1.3 | Cố tình vi phạm ranh giới thì CI đỏ | | |
| 1.5 | Log JSON có request ID, health endpoint, metrics endpoint nội bộ | A8, A10 | 1.2 | Log không chứa mật khẩu hay token; metrics không truy cập được từ ngoài | | |
| 1.6 | Hàng đợi job trong Postgres và worker | D5, B3 | 1.2 | Worker nhận và chạy được một job mẫu | | |
| 1.7 | Seed dữ liệu mẫu và một video mẫu | A9 | 1.2 | Một lệnh seed nạp xong dữ liệu | | |

### Giai đoạn 2: tính năng cơ bản (Phần A)

| # | Việc | Mục | Cần xong trước | Xong khi | Người làm | Trạng thái |
|---|---|---|---|---|---|---|
| 2.1 | Đăng ký, đăng nhập, đăng xuất, vai trò, giới hạn số lần thử | A1 | 1.2 | Các test nghiệm thu A1 pass | | |
| 2.2 | Email xác thực tài khoản và quên mật khẩu | A11 | 1.6, 2.1 | Các test nghiệm thu A11 pass | | |
| 2.3 | Hồ sơ và My List | A2 | 2.1 | Các test nghiệm thu A2 pass, kể cả test truy cập chéo tài khoản | | |
| 2.4 | Đồng bộ dữ liệu từ TMDB | A4 | 1.6 | Các test nghiệm thu A4 pass | | |
| 2.5 | Duyệt danh mục và cache cơ bản | A3 | 2.4 | Các test nghiệm thu A3 pass | | |
| 2.6 | Tìm kiếm chịu lỗi chính tả | A5 | 2.4 | Tìm "intersteller" ra "Interstellar" | | |
| 2.7 | Upload lên R2 và chuyển đổi video sang HLS | A6 | 1.6 | Các test nghiệm thu A6 pass, video mẫu phát được | | |
| 2.8 | Gói Free/Premium và thanh toán sandbox | A12 | 2.2 | Các test nghiệm thu A12 pass | | |
| 2.9 | Phát phim, kiểm tra gói, xem tiếp | A7 | 2.3, 2.7, 2.8 | Test end-to-end A7 pass | | |
| 2.10 | Xoá tài khoản và trang quyền riêng tư | A8 | 2.3, 2.8 | Xoá tài khoản thì dữ liệu liên quan bị xoá và gói bị huỷ | | |
| 2.11 | Dashboard và cảnh báo cơ bản | A10 | 1.5 | Dashboard có đủ metrics ở A10, cảnh báo đã thử kích hoạt | | |
| 2.12 | Deploy lên máy chủ production qua pipeline | A9 | 1.3 | Site chạy trên tên miền thật với HTTPS | | |
| 2.13 | Backup hằng đêm và thử khôi phục | A9 | 2.12 | Ghi lại ngày thử khôi phục và kết quả | | |

### Giai đoạn 3: nâng cao bắt buộc (Phần B)

| # | Việc | Mục | Cần xong trước | Xong khi | Người làm | Trạng thái |
|---|---|---|---|---|---|---|
| 3.1 | Phân trang keyset cho mọi danh sách | §4 | 2.3, 2.5 | Trang thứ 10.000 vẫn nhanh, có số đo | | |
| 3.2 | Chống cache stampede | B1 | 2.5 | 1.000 request đồng thời gây đúng một truy vấn | | |
| 3.3 | Circuit breaker và retry cho TMDB | B2 | 2.4 | Load test khi TMDB hỏng: không lỗi nào tới người dùng | | |
| 3.4 | Hàng đợi job đáng tin: nhiều worker, worker chết giữa chừng | B3 | 2.7 | Hai test nghiệm thu B3 pass | | |
| 3.5 | Refresh token rotation và phát hiện token bị đánh cắp | B4 | 2.1 | Test dùng lại token cũ pass | | |
| 3.6 | Giới hạn hồ sơ khi có request đồng thời | B5 | 2.3 | 10 request đồng thời, đúng 1 thành công | | |
| 3.7 | Ghi tiến độ xem theo lô (write-behind) | B6 | 2.9 | Load test 5.000 lần ghi mỗi giây đạt yêu cầu | | |
| 3.8 | Giới hạn 2 thiết bị và playback session | B8 | 2.9 | Thiết bị thứ ba bị từ chối, suất xem được giải phóng khi phiên hết hạn, gói hết hạn không gia hạn được phiên | | Hoàn thành ([kiểm thử tích hợp](../tests/integration/playback.mjs)) |
| 3.9 | Webhook thanh toán: chống trùng, chống sai thứ tự | B9 | 2.8 | Chỉ kích hoạt một lần khi nhận 5 bản gửi, giữ trạng thái khi nhận sai thứ tự và thử lại khi lỗi | | Hoàn thành ([kiểm thử tích hợp](../tests/integration/billing.mjs)) |
| 3.10 | Load test trang chủ trên production và công bố số đo | §9 | 3.1, 3.2 | Kết quả k6 commit vào repo, có số trước và sau tối ưu | | |
| 3.11 | Test mọi mục bắt buộc trong danh sách bảo mật | §8 | Giai đoạn 2 | Mỗi mục bắt buộc có test hoặc ghi chú | | |

### Giai đoạn 4: README và hoàn thiện

| # | Việc | Mục | Cần xong trước | Xong khi | Người làm | Trạng thái |
|---|---|---|---|---|---|---|
| 4.1 | README: link bằng chứng cho mọi khẳng định, link ghi chú quyết định, ghi công | §10 | Giai đoạn 3 | Không còn khẳng định nào thiếu link | | |
| 4.2 | Ước lượng năng lực, chỗ hệ thống hỏng, kế hoạch tách services | §10 | 3.10 | Các phần này có trong README, ghi rõ số đo và số ước lượng | | |
| 4.3 | Hướng dẫn thử site bằng thẻ test | §10 | 2.8 | Người lạ làm theo README thử được toàn bộ luồng | | |
| 4.4 | Review toàn bộ dự án theo bảng §14 | | 4.1, 4.2 | Mọi mục bắt buộc ở §14 đã xong và có bằng chứng | | |

### Giai đoạn 5: điểm cộng

Chỉ bắt đầu khi giai đoạn 4 đã xong. Thứ tự tuỳ nhóm chọn.

| # | Việc | Mục | Cần xong trước | Xong khi | Người làm | Trạng thái |
|---|---|---|---|---|---|---|
| 5.1 | Video mã hoá (DRM-lite) | B10 | 3.8 | Test nghiệm thu B10 pass | | |
| 5.2 | Chống dò email qua thời gian phản hồi, CAPTCHA | B11 | 3.5 | Test thời gian pass | | |
| 5.3 | Sandbox FFmpeg đầy đủ | B12 | 3.4 | Test cắt mạng và giới hạn file pass | | |
| 5.4 | Outbox | B13 | 3.4 | Test crash sau commit pass | | |
| 5.5 | Idempotency key | B14 | Giai đoạn 2 | Test gửi trùng request pass | | |
| 5.6 | Test sự cố trong CI cho mọi dòng ở §5 | B15 | Giai đoạn 3 | Mỗi dòng ở §5 có test tự động | | |
| 5.7 | Tracing | B16 | 1.5 | README có ảnh chụp một trace thật | | |
| 5.8 | SLO và error budget | B17 | 2.11 | Dashboard hiển thị SLO và error budget còn lại | | |
| 5.9 | Deploy không downtime | B18 | 2.12 | Load test trong lúc deploy không có request lỗi | | |
| 5.10 | Gợi ý phim | B19 | 2.9 | Gợi ý riêng theo hồ sơ, có lý do, tải riêng và tự ẩn nếu lỗi | | Hoàn thành ([kiểm thử API](../tests/integration/profiles.mjs), [kiểm thử giao diện](../apps/web/src/app/app.spec.ts)) |
| 5.11 | Đối soát thanh toán | B20 | 3.9 | Test webhook bị mất pass | | |
| 5.12 | Quét OWASP ZAP trong CI | §8 | 1.3 | Bước quét chạy trong pipeline | | |
