# LanShare

Gửi file giữa laptop Windows và điện thoại Android trong cùng mạng (LAN hoặc Wi-Fi). Không cần internet, không tài khoản, không thư viện ngoài.

## Dùng

1. Mở app trên cả hai máy. Mỗi máy hiện IP và **PIN nhận file** của nó.
2. Ở máy gửi: bấm **Tìm** (hoặc nhập IP), nhập PIN **của máy nhận**, rồi chọn file. Laptop kéo thả được. Điện thoại hiện sẵn thư viện ảnh/video (sau khi bạn cấp quyền), giữ một ảnh rồi kéo để chọn nhiều, có nút **File khác** và nhận file từ menu **Chia sẻ**; luôn hỏi lại trước khi gửi.
3. File nhận được nằm trong `Downloads\LanShare` (laptop) và `Download/LanShare` (điện thoại).

## Trên Windows

- Lần chạy đầu app hỏi có muốn **cài vào máy** (`%LOCALAPPDATA%\Programs\LanShare`), tạo lối tắt và **mở tường lửa** (chỉ cho máy trong mạng nội bộ, cần quyền quản trị). Mở lại bằng nút **Cài đặt...**
- Nếu tường lửa đang chặn, app hiện nút đỏ để mở.
- Xem file đã nhận ngay trong app, chọn thư mục lưu (tạo mới được).
- **Đổi PIN** thủ công hoặc tự đổi sau 10 phút / 1 giờ / 1 ngày / mỗi lần mở app. PIN đổi thì máy gửi phải nhập PIN mới.
- Giao diện sáng, tối hoặc theo hệ thống (ô chọn cạnh nút **Cài đặt...**).
- Gỡ: xoá thư mục cài và các lối tắt.

## Trên Android

- Đổi PIN thủ công hoặc theo giờ, giống bản Windows (chỉ đổi theo giờ khi app đang mở).
- Nút **Giao diện**: theo hệ thống, sáng hoặc tối.

## Thiết bị đã lưu

Lần đầu gửi, nhập PIN của máy nhận. Sau đó hai máy nhớ nhau **cả hai chiều**: chọn thiết bị trong danh sách rồi gửi, không cần PIN, kể cả khi PIN đã đổi. Nút **Tìm** tự cập nhật IP mới của máy đã lưu. Bỏ lưu: nút **Quên** (Windows) hoặc giữ tên thiết bị (Android) — làm trên máy nào thì máy đó không còn tin máy kia.

Cả hai máy phải dùng bản 4.0 trở lên.

## Giới hạn

- Điện thoại chỉ nhận file khi app đang mở trên màn hình.
- Android 10 trở lên.
- Khoá ghép đôi được gửi một lần dạng không mã hoá lúc nhập PIN; chỉ ghép đôi trên mạng tin cậy.
- PIN chỉ chặn gửi nhầm/gửi bậy; dữ liệu **không mã hoá**. Chỉ dùng trên mạng nhà hoặc mạng tin cậy.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Kết quả ở `dist/`. Thử giao thức: `powershell -ExecutionPolicy Bypass -File test\interop.ps1`.
