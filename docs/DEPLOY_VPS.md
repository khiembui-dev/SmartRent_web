# SmartRent trên VPS - 14/11/2026

Website: **https://hhmkk.id.vn**. Khu quản trị: **https://hhmkk.id.vn/admin**.

VPS `103.188.242.70`, Ubuntu 24.04 LTS, 4 CPU / 8 GB RAM. Dùng Docker Engine và Compose chính thức; frontend được build API thật và phục vụ qua Caddy, API ASP.NET Core 10 chạy Production, PostgreSQL 16.13 trong mạng nội bộ.

## Đã triển khai

- DNS tên miền trỏ về VPS; chứng chỉ Let's Encrypt hợp lệ và được Caddy quản lý/gia hạn. HTTP chuyển sang HTTPS.
- Một origin cho cả frontend và `/api`: tải trực tiếp `/admin`, `/rooms/...`, `/invoices/...` có SPA fallback đúng, cookie đăng nhập có `Secure` và `HttpOnly`.
- Khôi phục toàn bộ database và file upload từ máy local. Số lượng sau deploy: **15 cơ sở, 75 phòng, 317 khách, 42 hợp đồng, 103 hóa đơn, 41 ticket**. Không đổi mật khẩu tài khoản admin `khiem@gmail.com`.
- Không chuyển phiên đăng nhập/token reset từ máy local: bản snapshot đầu tiên không chứa dữ liệu `auth_tokens`. Đăng nhập lại trên domain bằng tài khoản hiện có.
- Chạy API bằng UID 1654; dùng SQL login `smartrent_app` riêng, mật khẩu ngẫu nhiên riêng cho VPS. Database và API không công khai cổng ra Internet.
- UFW chỉ cho SSH/HTTP/HTTPS; Fail2ban bảo vệ SSH. Chỉ proxy Caddy được tin cậy khi chuyển tiếp scheme/IP. Giới hạn đăng nhập, đăng ký, khôi phục mật khẩu và upload trong Production.
- File upload và Data Protection keys lưu bền vững trong volume. Đã thử tạo lại container và dùng lại liên kết tải tệp đã cấp trước đó.
- Chặn `.env`, `.git`, `App_Data`, route dev và OpenAPI trên web. Frontend production không xuất source map và không build ở chế độ mock.
- Service tự chạy cùng VPS; container tự khởi động lại khi tiến trình lỗi. Có healthcheck SQL/API/web và giới hạn kích thước log.
- Backup tự động khoảng **03:15-03:20 giờ Việt Nam** hằng ngày, giữ 14 ngày. Đã chạy backup và restore thử vào database tạm, kiểm tra SQL, file và khóa rồi xóa database kiểm tra.

Hai placeholder `demo/room.jpg` và `demo/signed.pdf` của bộ dữ liệu cũ vốn chỉ có metadata được phục hồi bằng ảnh/tài liệu minh họa rõ ràng. Không sửa metadata hoặc bản ký bất biến, không thay thế tệp thật của người dùng. `StorageName` chỉ hỗ trợ hai key legacy rỗng này và vẫn dùng tên UUID, không nhận đường dẫn tùy ý.

## Banking và dữ liệu local

Từ 28/11/2026 thanh toán tự động chuyển sang **Pay2S**: IPN ở **https://hhmkk.id.vn/api/v1/pay2s/ipn**, khóa và tài khoản nhận tiền nằm trong mục `Pay2S` của `appsettings.Production.json`. Thứ tự chuyển đổi (backup → migration 18 → cấu hình → deploy → thử hóa đơn nhỏ → tắt webhook ApiPay cũ) xem [Pay2S](PAY2S.md#server).

**Đã chuyển 28/11/2026** (release `20261127T184740Z-a23eb2bd`): backup trước migration, migration 18 (dọn 4 đơn QR cũ không gắn tiền, phiếu thu giữ nguyên), gộp `Pay2S` + `ReverseProxy` vào cấu hình, xóa `apipay.env`. Sau deploy: API/web healthy, IPN không ký trả 401 (Pay2S sẵn sàng, HTTPS qua proxy tin cậy), webhook ApiPay cũ 404; 17 trang công khai/khách/admin không lỗi trên Chrome, Edge, Firefox, WebKit (Safari), iPhone và Android giả lập. Release trước `20261127T063759Z-a7546325` được giữ để quay lui.

Pay2S gửi kết quả về `ipnUrl` của từng đơn nên có thể thử thanh toán thật ở máy local (tunnel HTTPS riêng) mà không ảnh hưởng production. Khóa chỉ ở User Secrets/cấu hình server, không trong Git.

**Database local và database VPS độc lập.** Thêm/sửa dữ liệu local sau deploy không tự đồng bộ lên website. Các cập nhật nghiệp vụ trên website được lưu trong PostgreSQL VPS.

## Email và AI

- Theo lựa chọn của chủ dự án, **SMTP để cấu hình sau**. Đăng nhập/đăng ký và các nghiệp vụ chính vẫn chạy; gửi thư đặt lại mật khẩu/mời khách cần SMTP trước khi sử dụng. `Email:FrontendUrl` đã là domain HTTPS, không còn localhost.
- Trợ lý AI dùng nguyên endpoint/model/key đã cấu hình local. Chủ dự án xác nhận chỉ có endpoint HTTP qua IP, nên kết nối từ VPS đến nhà cung cấp AI vẫn là HTTP; HTTPS website không mã hóa đoạn kết nối đó. Khóa chỉ ở backend.
- Ở lượt kiểm tra đầu, nhà cung cấp trả 503 với lỗi upstream 429 do hết hạn mức. **Sau khi hạn mức reset, đã kiểm tra thành công cả nhà cung cấp và một lượt hội thoại qua API website trên VPS: HTTP 200, có phản hồi trợ lý.** Giữ nguyên model `cx/gpt-6-luna`; nếu hạn mức của nhà cung cấp lại hết, cần chờ reset/nâng hạn mức, không thay khóa hoặc sửa SQL để xử lý lỗi đó.
- Log API không ghi raw response lỗi hoặc exception của nhà cung cấp AI để tránh phản chiếu khóa/thông tin nhạy cảm.

## Vị trí trên server

| Đường dẫn / volume | Nội dung |
|---|---|
| `/opt/smartrent/current` | Symlink tới source release đang chạy |
| `/opt/smartrent/releases/20261113T184645Z` | Release đầu tiên, sau đó đã cập nhật các sửa lỗi kiểm tra production |
| `/opt/smartrent/secrets/appsettings.Production.json` | Connection string, cấu hình AI/email, khóa Pay2S, proxy tin cậy, logging, Data Protection |
| `/opt/smartrent/secrets/db.env` | Tài khoản superuser dùng bởi container PostgreSQL |
| `/opt/smartrent/secrets/stack.env` | Domain và image tag release |
| `/opt/smartrent/backups` | Backup riêng tư, quyền root; không nằm trong web root |
| `smartrent-production-postgres-data` | Dữ liệu PostgreSQL |
| `smartrent-production-api-data` | File upload và khóa ký liên kết |
| `smartrent-production-caddy-data`, `smartrent-production-caddy-config` | Chứng chỉ và trạng thái HTTPS |

Thư mục secrets có quyền 700, các file cấu hình có quyền 600. File JSON được gắn read-only vào API và thuộc UID 1654 để ứng dụng đọc được. Khi sửa cấu hình bằng root, giữ owner/quyền này. Không commit/copy các file secrets vào source công khai.

## Các lệnh vận hành

SSH vào VPS bằng tài khoản của chủ dự án. Không lưu mật khẩu trong câu lệnh hoặc tài liệu.

```bash
# Kiểm tra toàn bộ dịch vụ và số lượng dữ liệu
bash /opt/smartrent/current/deploy/status.sh

# Xem trạng thái / log (không in docker inspect hoặc compose config đầy đủ vì có secrets)
bash /opt/smartrent/current/deploy/compose.sh ps
bash /opt/smartrent/current/deploy/compose.sh logs --tail=80 api web

# Khởi động lại ứng dụng
bash /opt/smartrent/current/deploy/compose.sh restart api web

# Sau khi thay đổi appsettings/env của API: recreate để nhận biến môi trường mới
bash /opt/smartrent/current/deploy/compose.sh up -d --no-build --force-recreate api

# Backup ngay và thử restore không ghi đè database đang chạy
bash /opt/smartrent/current/deploy/backup.sh
bash /opt/smartrent/current/deploy/verify-backup.sh

# Kiểm tra timer
systemctl list-timers smartrent-backup.timer
```

Không dùng `docker compose down -v`, không reset schema hoặc restore đè database đang có người sử dụng. `first-start.sh` chỉ dành cho khởi tạo; nó từ chối overwrite khi database đã có bảng mà chưa có marker khôi phục của release đó.

Backup gồm `database.dump`, `app-data.tar.gz`, thư mục secrets riêng tư, `source.tar.gz` và đường dẫn release. Bản backup cũng nhạy cảm như database: chỉ lưu/chuyển qua kênh quản trị. Đã tải một bản backup sau triển khai về thư mục private `%LOCALAPPDATA%\SmartRent\deploy` trên máy anh, ngoài Git. Lịch backup hằng ngày hiện lưu trên cùng VPS; để có sao lưu ngoài máy tự động, bổ sung kho lưu trữ riêng khi đã có thông tin của chủ dự án.

Khi cập nhật code: backup trước, đưa source mới vào release riêng, build image API/web rồi dùng `compose.sh up -d --no-build`. Giữ các volume và secrets hiện có. Nếu có migration, chạy đúng file migration bằng owner qua stdin vào `psql`; không nạp lại snapshot hoặc chạy baseline. Không chạy lại `prepare_server_config.py` để ghi đè cấu hình SMTP/AI đã chỉnh riêng ở server.

Khi có SMTP, thêm `Email:Host`, `Port`, `From`, `Username`, `Password`, `EnableSsl` vào JSON private, giữ `FrontendUrl=https://hhmkk.id.vn`, sau đó recreate API và kiểm tra thư đến bằng hộp thư của chủ dự án.

## Kiểm tra đã thực hiện

- Build Release/Debug và frontend thành công; 170 unit test đạt, 21 integration test cần database tạm riêng được bỏ qua trong lệnh chung (các bộ DB đã chạy ở những đợt hoàn thiện trước).
- 12 trang admin và 7 trang khách đã mở trong trình duyệt qua HTTPS, không có request API lỗi hoặc exception JavaScript trong lượt kiểm tra. Trang login, trang thanh toán và QR thật cũng đã được kiểm tra riêng.
- API các module chính trả 200 với admin; khách bị chặn khỏi dashboard admin bằng 403. Đăng nhập thực tế và cookie Secure đã kiểm tra trên domain.
- Kiểm tra upload/download và link riêng tư; phục hồi placeholder demo cũ; giữ tệp/khóa sau recreate container.
- Cổng PostgreSQL/API/Caddy admin không truy cập được từ ngoài. Route private/dev trả 404, HTTP chuyển HTTPS; rate limiter vẫn chặn khi client giả `X-Forwarded-For`.
- Backup và restore thử đạt. Tình trạng dịch vụ cuối kiểm tra là `healthy`; AI đã có phản hồi qua API website. Email chưa bật theo lựa chọn của chủ dự án; không thực hiện gửi email hoặc chuyển tiền ngân hàng thật trong kiểm tra.

Tài liệu cấu hình: [Docker Ubuntu](https://docs.docker.com/engine/install/ubuntu/), [Caddy HTTPS](https://caddyserver.com/docs/automatic-https), [Data Protection](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0).
