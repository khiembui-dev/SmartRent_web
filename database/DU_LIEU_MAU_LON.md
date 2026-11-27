# Bộ dữ liệu mẫu lớn cho local

Đã nạp vào PostgreSQL Docker local ngày 14/11/2026, bổ sung đúng **10 cơ sở, 50 phòng, 300 khách hàng, 30 hợp đồng, 80 hóa đơn và 30 ticket**. Dữ liệu cũ và tài khoản admin được giữ nguyên.

| Loại dữ liệu | Thêm mới | Tổng sau khi nạp trên máy hiện tại |
|---|---:|---:|
| Cơ sở | 10 | 15 |
| Phòng | 50 | 75 |
| Khách hàng (`role=user`) | 300 | 317 |
| Hợp đồng | 30 | 42 |
| Hóa đơn | 80 | 103 |
| Ticket | 30 | 41 |

## Xem dữ liệu

Tải lại các trang admin ở `http://localhost:5174/admin`. Có thể tìm theo mã `DEMO1-CS`, `DEMO1-KH`, `DEMO1-CON`, `DEMO1-TK`. Phòng có mã `D0101` đến `D1005`; hóa đơn dùng mã `HD-...` do `next_code('HD')` cấp, tương thích nội dung chuyển khoản mới.

Tài khoản khách mẫu:

- Email từ `demo001@smartrent.example.test` đến `demo300@smartrent.example.test`.
- Khi nạp bộ dữ liệu lần đầu, nhập mật khẩu demo tại dấu nhắc hoặc đặt biến môi trường `SMARTRENT_DEMO_PASSWORD`.
- Tất cả có role `user`, mỗi tài khoản dùng salt/hash ASP.NET Identity riêng.
- `demo001` đến `demo030` là người đại diện của 30 hợp đồng. `demo031` đến `demo060` là người ở cùng. Các khách còn lại chưa có hợp đồng để thử tìm kiếm, đặt lịch hoặc lập hợp đồng mới.
- Một số hồ sơ cố ý không có ngày sinh để kiểm tra luồng lập hợp đồng cho khách thiếu ngày sinh.

Các địa chỉ và số điện thoại là thông tin minh họa; tên/mã tỉnh và phường lấy từ danh mục hành chính đang dùng trong source. Không gửi email, không tạo đơn hoặc giao dịch ở cổng thanh toán (Pay2S) khi nạp bộ dữ liệu.

## Tình huống có sẵn

- 50 phòng: 30 đang ở, 10 trống và công khai trên trang khách, 5 giữ cọc, 3 bảo trì, 2 ngừng sử dụng.
- 30 hợp đồng đang ở, có người ở cùng, giá chốt, số điện nước ban đầu, tiền cọc và tệp PDF minh họa có nội dung rõ ràng không có giá trị pháp lý. Năm hợp đồng sắp hết hạn trong 25 ngày tính từ lúc nạp.
- 80 hóa đơn phát hành: 20 trả đủ, 10 trả một phần, 50 chưa trả. Các kỳ tính theo tháng lúc nạp; chỉ số điện nước nối tiếp, kỳ hiện tại chỉ tính đến thời điểm tạo dữ liệu.
- 30 ticket: mỗi trạng thái `new`, `accepted`, `in_progress`, `waiting`, `resolved`, `closed` có 5 bản ghi; có mô tả, trao đổi, lịch sử, người phụ trách và hạn xử lý.
- Bổ sung sổ tiền mặt mẫu (30 khoản cọc và 30 khoản thu hóa đơn), kỳ tính tiền và thông báo để các màn hình liên quan có dữ liệu nhất quán. Đây là dữ liệu mô phỏng trong SQL, không phải xác nhận nhận tiền thật.

## Nạp trên máy khác hoặc chạy lại

Mở Docker Desktop. Ở thư mục gốc dự án chạy:

```powershell
docker compose up -d db
python database/tools/load_large_demo.py
```

Cần Python 3 và database đã cài schema/migration hiện tại, có admin đang hoạt động. Trình nạp chỉ dùng thư viện chuẩn Python, không cần cài thêm package.

Script sao lưu database vào `backend/src/SmartRent.Api/App_Data/maintenance/before_large_demo_*.dump`, chép tệp PDF thật vào thư mục tệp của backend rồi nạp SQL trong **một transaction**. Giữ nguyên trigger và constraint; lỗi nạp sẽ rollback toàn bộ bản ghi của lượt nạp. Không reset volume hoặc thay đổi cấu hình kết nối SQL.

UUID cố định theo bộ `smartrent-large-demo-v1`. Chạy lại khi bộ dữ liệu còn đầy đủ sẽ bỏ qua, không tạo thêm 50 phòng hoặc 300 khách lần nữa. Nếu chỉ còn một phần bộ dữ liệu, script dừng để kiểm tra, tránh ghi đè các bản ghi đã được chỉnh sửa/sử dụng.

File liên quan:

- `demo_large.sql`: quan hệ và dữ liệu nghiệp vụ; được trình nạp cung cấp cấu hình tạm thời.
- `tools/load_large_demo.py`: sao lưu, tạo hash mật khẩu, chép PDF và nạp transaction.
- `demo-assets/hop-dong-minh-hoa.pdf`: tệp minh họa dùng trong hợp đồng; được commit cùng source để máy khác có thể tải tệp sau khi nạp.
- `tools/build_demo_contract.py`: công cụ tùy chọn tạo lại PDF trên Windows; chỉ công cụ biên soạn này cần `reportlab` và `pymupdf`. Không cần chạy khi nạp dữ liệu thông thường.

Bộ dữ liệu này không nằm trong `database/docker/init.sql` và không tự nạp khi cài database mới.
