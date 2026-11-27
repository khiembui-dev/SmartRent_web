# Thanh toán tự động qua Pay2S

Từ 28/11/2026 SmartRent dùng **Pay2S (Collection Link V1)** để khách trả hóa đơn bằng QR chuyển khoản. Hóa đơn tự chuyển sang *Đã thanh toán* khi Pay2S báo kết quả (IPN). Cổng thanh toán cũ (ApiPay) đã gỡ hoàn toàn khỏi code và cấu hình.

Tài liệu Pay2S: https://developer.pay2s.vn/docs/ (mục *Cổng thanh toán*, *IPN*, *Chữ ký*).

## Luồng hoạt động

```
Khách mở /invoices/{id}/pay
  └─ POST /api/v1/portal/pay2s/invoices/{id}/payment-request
       ├─ Pay2SStore.ReserveAsync   khóa theo hóa đơn, kiểm tra còn nợ, tái sử dụng đơn cùng số tiền
       ├─ Pay2SClient.CreateAsync   POST https://payment.pay2s.vn/v1/gateway/api/create (ký HMAC-SHA256)
       ├─ Pay2SStore.SaveCheckout   lưu QR, nội dung chuyển khoản, link thanh toán vào gateway_orders
       └─ hủy đơn cũ khác số tiền    POST /v1/gateway/api/cancel
Khách quét QR, chuyển khoản vào tài khoản MB đã liên kết trong Pay2S
Pay2S khớp giao dịch theo nội dung (orderInfo) → POST {ipnUrl} = /api/v1/pay2s/ipn
  ├─ Pay2SIpnController   bắt buộc HTTPS, kiểm m2signature, lưu gateway_events (COMMIT) rồi trả {"success": true}
  └─ Pay2SWorker          ghi phiếu thu (PaymentLedger), đánh dấu đơn 'paid', thông báo khách — cùng một transaction
Trang thanh toán hỏi lại server mỗi 5 giây → hiện "Thanh toán thành công"
```

Những điểm an toàn:

- Số tiền, tài khoản nhận, `ipnUrl`, `redirectUrl` do server quyết định; trình duyệt không gửi được.
- Không tin `redirectUrl` hay nút "đã chuyển tiền": chỉ IPN có chữ ký hợp lệ mới ghi thu.
- IPN gửi lại (Pay2S retry 5s, 15s, 60s, 300s) không thu hai lần: khóa `event_key = P2S-{transId}-{resultCode}`, khóa `payments.idempotency_key = pay2s:{event_key}`.
- Sai số tiền, số dư hóa đơn đã đổi, không tìm thấy đơn → vào **Đối soát chuyển khoản tự động** ở trang Hóa đơn (admin), không tự ghi thu.
- `resultCode = 2` (đơn bị hủy/hết hạn) → đơn thôi hiển thị, lần mở trang sau tạo đơn mới.
- Mỗi đơn có `ipnUrl` riêng nên đơn tạo ở máy local chỉ báo về máy local, đơn ở production chỉ báo về production.

## Nội dung chuyển khoản

Pay2S yêu cầu `orderInfo` 10–32 chữ/số và **không lặp giữa các đơn**. SmartRent dùng mã hóa đơn bỏ gạch + 6 ký tự ngẫu nhiên, ví dụ `HD-00000178` → `HD00000178K7QM2X`. Số dư đổi (ví dụ đã thu một phần) thì tạo đơn mới với nội dung mới và hủy đơn cũ bên Pay2S.

## Code

| File | Vai trò |
|---|---|
| `backend/src/SmartRent.Api/Features/Pay2S/Pay2SOptions.cs` | Cấu hình mục `Pay2S`, điều kiện `Ready` |
| `Features/Pay2S/Pay2SSignature.cs` | Chuỗi ký tạo đơn/hủy đơn, kiểm `m2signature` của IPN, đọc IPN |
| `Features/Pay2S/Pay2SClient.cs` | Gọi API tạo đơn và hủy đơn; kiểm phản hồi, chặn link lạ, lỗi không lộ thông điệp nhà cung cấp |
| `Features/Pay2S/Pay2SStore.cs` | Giữ chỗ đơn, lưu QR, inbox IPN, worker ghi sổ thu |
| `Features/Pay2S/Pay2SSetup.cs` | Đăng ký dịch vụ, worker, cổng riêng chỉ nhận IPN cho tunnel local |
| `Features/Pay2S/PortalPay2SController.cs` | API trang thanh toán của khách |
| `Features/Pay2S/Pay2SIpnController.cs` | `POST /api/v1/pay2s/ipn` |
| `Features/Pay2S/AdminPaymentEventsController.cs` | Admin xem/kiểm tra lại/liên kết phiếu thu/bỏ qua khoản cần đối soát |
| `Common/ReverseProxySetup.cs` | Chỉ tin `X-Forwarded-*` từ Caddy (`ReverseProxy:TrustedProxies`) |
| `database/18_payment_gateway.sql` | Tạo `gateway_orders`/`gateway_events`; database từng dùng cổng cũ thì đổi tên bảng và dọn dữ liệu kỹ thuật không gắn tiền (phiếu thu giữ nguyên) |
| `frontend/src/pages/customer/invoices/invoice-page.js` | Trang hóa đơn và trang thanh toán QR của khách |
| `frontend/src/pages/admin/payment-review.js` | Bảng đối soát ở trang Hóa đơn (admin) |

## Cấu hình

Mục `Pay2S` (không bao giờ đặt trong `appsettings.json`, `.env` hay `frontend/.env.local` vì repo công khai):

| Khóa | Ý nghĩa |
|---|---|
| `PartnerCode`, `AccessKey`, `SecretKey` | Lấy ở Pay2S → *Tích hợp Website/Application* |
| `BankId` | Mã ngân hàng Pay2S: `MBB` (MB Bank), `VCB`, `TCB`, `ACB`, `BIDV`, `CTG`, `TPB` |
| `AccountNumber` | Số tài khoản nhận tiền đã liên kết trong mục *Ngân hàng* của Pay2S |
| `Enabled` | Bật thanh toán tự động |
| `IpnUrl` | URL HTTPS công khai, đường dẫn đúng `/api/v1/pay2s/ipn` |
| `ReturnBaseUrl` | Gốc website **HTTPS** để Pay2S đưa khách quay lại (Pay2S trả 400 "redirectUrl phải sử dụng HTTPS" nếu là HTTP); trống thì lấy gốc của `IpnUrl` |
| `Sandbox` | `true` chỉ khi dùng khóa thử nghiệm (Pay2S trả `isDemo`); production để `false` |
| `IpnListenerPort` | Chỉ dùng ở local: cổng tunnel chỉ nhận IPN |
| `IpnListenerReturnTo` | Chỉ dùng ở local: khách quay về `https://<tunnel>/invoices/{id}/pay` được chuyển tiếp sang frontend này (`http://localhost:5174`) |

### Máy local

1. Mở cửa sổ PowerShell riêng, chạy `.\backend\configure-pay2s-local.ps1`. Nhập Partner code, Access key, Secret key (ẩn), mã ngân hàng `MBB` và số tài khoản. Script ghi vào .NET User Secrets (`smartrent-api`).
2. Bật Docker, chạy `.\backend\start-pay2s-local.ps1`. Script build backend, mở Cloudflare Quick Tunnel HTTPS cho cổng 5081 (chỉ nhận POST IPN), chạy API ở `127.0.0.1:5080` với `Pay2S:Enabled=true`, `IpnUrl` và `ReturnBaseUrl` là tunnel HTTPS (đường quay về được chuyển tiếp sang `http://localhost:5174`).
3. Chạy frontend `npm run dev -- --port 5174`, đăng nhập bằng tài khoản khách, mở hóa đơn → *Thanh toán*. Chuyển khoản thật theo QR; hóa đơn tự cập nhật sau khi Pay2S báo về.
4. Thử xong: `.\backend\stop-pay2s-local.ps1`, rồi chạy backend bình thường (`dotnet run`, Pay2S tắt).

Muốn thử không mất tiền: dùng khóa của tài khoản sandbox Pay2S (trả lời *y* ở câu hỏi sandbox), sau đó giả lập thanh toán bằng `POST https://payment.pay2s.vn/v1/gateway/api/simulate-payment` (header `Authorization: Bearer <demo secret key>`, body `{"orderId": "<id đơn 32 ký tự>", "resendIpn": true}`). `orderId` là `id` của đơn trong `gateway_orders` bỏ dấu gạch.

### Server

`deploy/tools/prepare_server_config.py` chép mục `Pay2S:*` từ User Secrets máy này vào `appsettings.Production.json` (ngoài Git), đặt `Enabled=true`, `IpnUrl=https://hhmkk.id.vn/api/v1/pay2s/ipn`, `ReturnBaseUrl=https://hhmkk.id.vn`, và `ReverseProxy:TrustedProxies` của Caddy. Script từ chối chạy nếu thiếu khóa hoặc đang là khóa sandbox. Không còn file `apipay.env`.

Thứ tự chuyển production từ ApiPay sang Pay2S:

1. Sao lưu database (`deploy/backup.sh`).
2. Chạy migration: `psql -v ON_ERROR_STOP=1 -f database/18_payment_gateway.sql` (đổi tên bảng cũ, dọn đơn/QR cũ không gắn tiền, phiếu thu giữ nguyên; chạy lại an toàn).
3. Gộp mục `Pay2S` (khóa từ User Secrets, `Enabled=true`, `IpnUrl`/`ReturnBaseUrl` của domain) và `ReverseProxy:TrustedProxies` (IP Caddy `172.30.77.10,::ffff:172.30.77.10`) vào `/opt/smartrent/secrets/appsettings.Production.json`, giữ owner 1654 và quyền 600. Không chạy lại `prepare_server_config.py` trên server đang dùng (ghi đè cấu hình SMTP/AI riêng). Build image release mới, đổi `RELEASE_TAG` + symlink `current`, `compose.sh up -d --no-build`.
4. Thử một hóa đơn nhỏ: QR hiện, chuyển khoản, hóa đơn tự sang *Đã thanh toán*.
5. Trên dashboard ApiPay, tắt hoặc xóa webhook `https://hhmkk.id.vn/api/v1/apipay/webhook` (endpoint này đã gỡ, sẽ trả 404).

## Kiểm thử

- Unit (không cần database): `dotnet test backend/tests/SmartRent.Api.Tests --filter FullyQualifiedName~Pay2S` — chữ ký đối chiếu với HMAC tính độc lập, request/response tạo đơn, phản hồi demo, lỗi không lộ khóa, IPN sai chữ ký, nội dung chuyển khoản, điều kiện `Ready`.
- Tích hợp + HTTP: `python backend/tests/run_pay2s.py` — tạo database tạm `smartrent_audit_*` từ schema hiện tại, chạy migration 18 hai lần, chạy test tích hợp (tạo/tái sử dụng đơn, IPN trả đúng một lần, sai số tiền, đơn lạ, đối tác khác, đơn hủy, đổi số dư tạo đơn mới và hủy đơn cũ, đối soát admin) và kiểm tra HTTP thật (401/403/404, HTTPS bắt buộc, cổng IPN chặn route khác, IPN ký đúng được worker ghi thu). Không gọi Pay2S, xóa database tạm khi xong.

## Đã kiểm tra với Pay2S thật (28/11/2026)

Trên bản sao database local, qua tunnel HTTPS công khai: Pay2S production tạo đơn và QR thật (MBB, đúng tài khoản và tên người nhận, ảnh QR PNG), mở lại trang dùng lại đơn cũ, IPN sửa số tiền bị 401, IPN ký đúng trả `{"success": true}`, hóa đơn tự chuyển *Đã thanh toán* với phiếu thu `bank_transfer`, khách nhận thông báo, **Tiền phòng đã đóng đến** tự tăng tới ngày cuối kỳ của hóa đơn, gửi lại IPN không thu trùng; đơn thử đã hủy bên Pay2S. Bước còn lại chỉ có thể thử bằng tiền thật: Pay2S khớp giao dịch ngân hàng và tự gửi IPN.

## Tiền phòng đã đóng đến

Hợp đồng có thêm `rentPaid { paidThrough, daysLeft }` (`ContractSql.RentPaid`): dựa trên hóa đơn tiền phòng (`periodic`/`final`, không phải hóa đơn chỉ điện nước) đã phát hành; còn hóa đơn chưa trả đủ thì dừng ở ngày trước kỳ chưa trả sớm nhất, trả hết thì là ngày cuối kỳ gần nhất. Mốc tự tăng ngay khi phiếu thu được ghi (Pay2S hoặc thu tay); thời hạn hợp đồng không đổi. Hiện ở trang Hợp đồng và Tài khoản của khách (chỉ người đại diện) và chi tiết hợp đồng của admin.
